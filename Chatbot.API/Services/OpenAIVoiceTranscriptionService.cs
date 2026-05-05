using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using Chatbot.API.Configurations;
using Chatbot.API.Services.Interfaces;
using Microsoft.Extensions.Options;

namespace Chatbot.API.Services
{
    public class OpenAIVoiceTranscriptionService : IVoiceTranscriptionService
    {
        private readonly HttpClient _httpClient;
        private readonly OpenAISettings _openAiSettings;
        private readonly TelegramVoiceOptions _voiceOptions;
        private readonly ILogger<OpenAIVoiceTranscriptionService> _logger;

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true
        };

        public OpenAIVoiceTranscriptionService(
            HttpClient httpClient,
            IOptions<OpenAISettings> openAiSettings,
            IOptions<TelegramVoiceOptions> voiceOptions,
            ILogger<OpenAIVoiceTranscriptionService> logger)
        {
            _httpClient = httpClient;
            _openAiSettings = openAiSettings.Value;
            _voiceOptions = voiceOptions.Value;
            _logger = logger;
        }

        public async Task<string?> TranscribeAsync(
            byte[] audioBytes,
            string fileName,
            string? contentType,
            CancellationToken cancellationToken = default)
        {
            if (audioBytes == null || audioBytes.Length == 0)
            {
                return null;
            }

            var model = FirstNonEmpty(
                _voiceOptions.TranscriptionModel,
                _openAiSettings.TranscriptionModel,
                "whisper-1");

            using var request = new HttpRequestMessage(
                HttpMethod.Post,
                "https://api.openai.com/v1/audio/transcriptions");

            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _openAiSettings.ApiKey);

            using var form = new MultipartFormDataContent();
            form.Add(new StringContent(model), "model");
            form.Add(new StringContent("vi"), "language");
            form.Add(new StringContent("json"), "response_format");

            var audioContent = new ByteArrayContent(audioBytes);
            audioContent.Headers.ContentType = new MediaTypeHeaderValue(
                string.IsNullOrWhiteSpace(contentType) ? "audio/ogg" : contentType.Trim());

            form.Add(audioContent, "file", NormalizeFileName(fileName));
            request.Content = form;

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Max(5, _voiceOptions.TranscriptionTimeoutSeconds)));

            using var response = await _httpClient.SendAsync(request, timeoutCts.Token);
            var rawJson = await response.Content.ReadAsStringAsync(timeoutCts.Token);

            if (!response.IsSuccessStatusCode)
            {
                throw new HttpRequestException(
                    $"OpenAI transcription error. StatusCode={(int)response.StatusCode}, Body={rawJson}");
            }

            var result = JsonSerializer.Deserialize<TranscriptionResponse>(rawJson, JsonOptions);
            var text = result?.Text?.Trim();

            _logger.LogInformation(
                "Voice transcription completed. Bytes={Bytes}, TextLength={TextLength}",
                audioBytes.Length,
                text?.Length ?? 0);

            return string.IsNullOrWhiteSpace(text) ? null : text;
        }

        private static string NormalizeFileName(string? fileName)
        {
            var normalized = string.IsNullOrWhiteSpace(fileName)
                ? "voice.ogg"
                : Path.GetFileName(fileName.Trim());

            if (string.IsNullOrWhiteSpace(Path.GetExtension(normalized)))
            {
                normalized += ".ogg";
            }

            return normalized;
        }

        private static string FirstNonEmpty(params string?[] values)
        {
            foreach (var value in values)
            {
                if (!string.IsNullOrWhiteSpace(value))
                    return value.Trim();
            }

            return string.Empty;
        }

        private sealed class TranscriptionResponse
        {
            [JsonPropertyName("text")]
            public string? Text { get; set; }
        }
    }
}
