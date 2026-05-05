namespace Chatbot.API.Models.Telegram
{
    public class TelegramDownloadedFile
    {
        public string FileId { get; set; } = string.Empty;
        public string FilePath { get; set; } = string.Empty;
        public string FileName { get; set; } = "voice.ogg";
        public string? ContentType { get; set; }
        public byte[] Content { get; set; } = Array.Empty<byte>();
    }
}
