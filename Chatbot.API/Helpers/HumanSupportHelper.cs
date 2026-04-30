namespace Chatbot.API.Helpers
{
    public static class HumanSupportHelper
    {
        public const string TelegramQuickAction = "Gap nhan vien";

        public static bool LooksLikeHumanSupportOrAfterSalesRequest(string? message)
        {
            var text = NormalizeText(message);

            string[] keywords =
            {
                "bao hanh",
                "loi xe",
                "xe bi loi",
                "hong xe",
                "doi tra",
                "hoan tien",
                "khieu nai",
                "giao hang",
                "van chuyen",
                "thanh toan",
                "chuyen khoan",
                "don hang",
                "ma don",
                "gap nhan vien",
                "lien he nhan vien",
                "lien he tu van",
                "lien he shop",
                "nhan vien tu van",
                "tu van vien",
                "admin",
                "ho tro truc tiep",
                "nguoi that"
            };

            return keywords.Any(k => text.Contains(k, StringComparison.Ordinal));
        }

        public static string BuildReply(string? message, string? channel = null)
        {
            var text = NormalizeText(message);
            var suffix = BuildSupportSuffix(channel);

            if (text.Contains("bao hanh", StringComparison.Ordinal) ||
                text.Contains("loi xe", StringComparison.Ordinal) ||
                text.Contains("xe bi loi", StringComparison.Ordinal) ||
                text.Contains("hong xe", StringComparison.Ordinal))
            {
                return "Rất tiếc vì xe của bạn đang gặp vấn đề. Với trường hợp bảo hành hoặc lỗi xe, nhân viên cần kiểm tra tình trạng xe, thời gian mua và chính sách áp dụng. " + suffix;
            }

            if (text.Contains("don hang", StringComparison.Ordinal) ||
                text.Contains("ma don", StringComparison.Ordinal) ||
                text.Contains("giao hang", StringComparison.Ordinal) ||
                text.Contains("van chuyen", StringComparison.Ordinal))
            {
                return "Để kiểm tra thông tin đơn hàng hoặc giao hàng, bạn cần đăng nhập để hệ thống bảo vệ thông tin cá nhân. " + suffix;
            }

            if (text.Contains("thanh toan", StringComparison.Ordinal) ||
                text.Contains("chuyen khoan", StringComparison.Ordinal) ||
                text.Contains("hoan tien", StringComparison.Ordinal))
            {
                return "Với vấn đề thanh toán hoặc hoàn tiền, nhân viên cần kiểm tra giao dịch cụ thể. " + suffix;
            }

            return "Vấn đề này có thể cần nhân viên kiểm tra trực tiếp. " + suffix;
        }

        public static string AppendTelegramSupportLink(string reply, string? supportUrl)
        {
            if (string.IsNullOrWhiteSpace(supportUrl))
            {
                return reply;
            }

            var trimmedReply = (reply ?? string.Empty).Trim();

            if (trimmedReply.Contains(supportUrl, StringComparison.OrdinalIgnoreCase))
            {
                return trimmedReply;
            }

            return $"{trimmedReply}\n\nMở chat CSKH: {supportUrl}";
        }

        private static string BuildSupportSuffix(string? channel)
        {
            if (string.Equals(channel, "telegram", StringComparison.OrdinalIgnoreCase))
            {
                return "Bạn bấm \"Gặp nhân viên\" trên menu Telegram để lấy link chat CSKH trên website nhé.";
            }

            return "Bạn có thể bấm **Gặp nhân viên** để được hỗ trợ chi tiết hơn nhé.";
        }

        private static string NormalizeText(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return string.Empty;

            var text = value.Trim().ToLowerInvariant();

            text = text
                .Replace('à', 'a').Replace('á', 'a').Replace('ạ', 'a').Replace('ả', 'a').Replace('ã', 'a')
                .Replace('â', 'a').Replace('ầ', 'a').Replace('ấ', 'a').Replace('ậ', 'a').Replace('ẩ', 'a').Replace('ẫ', 'a')
                .Replace('ă', 'a').Replace('ằ', 'a').Replace('ắ', 'a').Replace('ặ', 'a').Replace('ẳ', 'a').Replace('ẵ', 'a')
                .Replace('è', 'e').Replace('é', 'e').Replace('ẹ', 'e').Replace('ẻ', 'e').Replace('ẽ', 'e')
                .Replace('ê', 'e').Replace('ề', 'e').Replace('ế', 'e').Replace('ệ', 'e').Replace('ể', 'e').Replace('ễ', 'e')
                .Replace('ì', 'i').Replace('í', 'i').Replace('ị', 'i').Replace('ỉ', 'i').Replace('ĩ', 'i')
                .Replace('ò', 'o').Replace('ó', 'o').Replace('ọ', 'o').Replace('ỏ', 'o').Replace('õ', 'o')
                .Replace('ô', 'o').Replace('ồ', 'o').Replace('ố', 'o').Replace('ộ', 'o').Replace('ổ', 'o').Replace('ỗ', 'o')
                .Replace('ơ', 'o').Replace('ờ', 'o').Replace('ớ', 'o').Replace('ợ', 'o').Replace('ở', 'o').Replace('ỡ', 'o')
                .Replace('ù', 'u').Replace('ú', 'u').Replace('ụ', 'u').Replace('ủ', 'u').Replace('ũ', 'u')
                .Replace('ư', 'u').Replace('ừ', 'u').Replace('ứ', 'u').Replace('ự', 'u').Replace('ử', 'u').Replace('ữ', 'u')
                .Replace('ỳ', 'y').Replace('ý', 'y').Replace('ỵ', 'y').Replace('ỷ', 'y').Replace('ỹ', 'y')
                .Replace('đ', 'd');

            return text;
        }
    }
}
