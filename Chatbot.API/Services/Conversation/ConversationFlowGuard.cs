using Chatbot.API.Models.Intent;

namespace Chatbot.API.Services.Conversation
{
    public static class ConversationFlowGuard
    {
        public static bool IsStandaloneCatalogCommand(string text, ParsedIntent intent)
        {
            text = Normalize(text);

            return intent.IsProductCountQuery
                || LooksLikeRankingCommand(text)
                || text.Contains("shop co")
                || text.Contains("ben minh ban")
                || text.Contains("cua hang co")
                || text.Contains("liet ke")
                || text.Contains("danh sach")
                || text.Contains("xe re nhat")
                || text.Contains("xe dat nhat")
                || text.Contains("mau tot nhat cua shop")
                || text.Contains("xe tot nhat cua shop");
        }
        private static bool LooksLikeRankingCommand(string text)
        {
            return text.Contains("xe re nhat")
                || text.Contains("mau re nhat")
                || text.Contains("xe dat nhat")
                || text.Contains("mau dat nhat")
                || text.Contains("xe tot nhat")
                || text.Contains("mau tot nhat")
                || text.Contains("tot nhat cua shop")
                || text.Contains("re nhat cua shop")
                || text.Contains("dat nhat cua shop");
        }
        public static bool IsCategoryCatalogQuestion(string text, ParsedIntent intent)
        {
            text = Normalize(text);

            bool hasCategory =
                text.Contains("xe ga") ||
                text.Contains("tay ga") ||
                text.Contains("xe so") ||
                text.Contains("con tay") ||
                text.Contains("xe con");

            bool asksCatalog =
                text.Contains("co khong") ||
                text.Contains("co xe nao") ||
                text.Contains("cho xem") ||
                text.Contains("liet ke") ||
                text.Contains("shop co") ||
                text.Contains("cua hang co");

            return hasCategory &&
                   asksCatalog &&
                   (intent.MentionedProducts == null || intent.MentionedProducts.Count == 0);
        }

        public static bool IsPolicyCommand(string text, ParsedIntent intent)
        {
            text = Normalize(text);

            return string.Equals(intent.IntentType, ChatFlowType.PolicyInfo, StringComparison.OrdinalIgnoreCase)
                || string.Equals(intent.IntentType, ChatFlowType.ServiceInfo, StringComparison.OrdinalIgnoreCase)
                || string.Equals(intent.IntentType, ChatFlowType.RagPolicy, StringComparison.OrdinalIgnoreCase)
                || string.Equals(intent.RouteFlow, ChatFlowType.PolicyInfo, StringComparison.OrdinalIgnoreCase)
                || string.Equals(intent.RouteFlow, ChatFlowType.ServiceInfo, StringComparison.OrdinalIgnoreCase)
                || string.Equals(intent.RouteFlow, ChatFlowType.RagPolicy, StringComparison.OrdinalIgnoreCase)
                || text.Contains("bao hanh")
                || text.Contains("tra gop")
                || text.Contains("lai suat")
                || text.Contains("giay to")
                || text.Contains("ho so")
                || text.Contains("thu tuc")
                || text.Contains("doi tra")
                || text.Contains("bao duong")
                || text.Contains("sua chua");
        }

        public static bool IsPickBest(string text)
        {
            text = Normalize(text);

            return text.Contains("chon cho t")
                || text.Contains("chon cho toi")
                || text.Contains("chon cho minh")
                || text.Contains("chon giup")
                || text.Contains("chon 1 xe")
                || text.Contains("chon mot xe")
                || text.Contains("chon 1 mau")
                || text.Contains("chon mot mau")
                || text.Contains("chon xe nao")
                || text.Contains("chon mau nao")
                || text.Contains("chot mau nao")
                || text.Contains("chot xe nao")
                || text.Contains("chot mau")
                || text.Contains("chot xe")
                || text.Contains("lay xe nao")
                || text.Contains("lay mau nao")
                || text.Contains("mau nao tot nhat")
                || text.Contains("xe nao tot nhat")
                || text.Contains("mau nao phu hop nhat")
                || text.Contains("xe nao phu hop nhat");
        }

        public static string Normalize(string? value)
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