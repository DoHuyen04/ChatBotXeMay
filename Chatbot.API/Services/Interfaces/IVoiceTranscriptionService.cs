namespace Chatbot.API.Services.Interfaces
{
    public interface IVoiceTranscriptionService
    {
        Task<string?> TranscribeAsync(
            byte[] audioBytes,
            string fileName,
            string? contentType,
            CancellationToken cancellationToken = default);
    }
}
