namespace Chatbot.API.Configurations
{
    public class TelegramVoiceOptions
    {
        public bool Enabled { get; set; } = true;
        public int MaxDurationSeconds { get; set; } = 60;
        public long MaxFileSizeBytes { get; set; } = 10 * 1024 * 1024;
        public int TranscriptionTimeoutSeconds { get; set; } = 45;
        public string TranscriptionModel { get; set; } = "whisper-1";
    }
}
