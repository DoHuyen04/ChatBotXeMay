namespace Chatbot.API.Configurations
{
    public class OpenAISettings
    {
        public string ApiKey { get; set; } = string.Empty;
        public string Model { get; set; } = string.Empty;
        public string TranscriptionModel { get; set; } = string.Empty;
    }
}
