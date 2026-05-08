using System.Text.RegularExpressions;
using Chatbot.API.Models.Intent;

namespace Chatbot.API.Services.Conversation
{
    public static class LookupConversationRules
    {
        public static bool LooksLikeDirectProductLookup(string message, ParsedIntent parsedIntent)
        {
            if (string.IsNullOrWhiteSpace(message) || parsedIntent == null)
                return false;

            var text = message.Trim().ToLowerInvariant();

            bool hasLookupKeyword =
                text.Contains("giá") ||
                text.Contains("gia") ||
                text.Contains("bao nhiêu") ||
                text.Contains("bao nhieu") ||
                text.Contains("còn hàng") ||
                text.Contains("con hang") ||
                text.Contains("tồn kho") ||
                text.Contains("ton kho") ||
                text.Contains("có sẵn") ||
                text.Contains("co san") ||
                text.Contains("còn mấy chiếc") ||
                text.Contains("con may chiec") ||
                text.Contains("bao nhiêu chiếc") ||
                text.Contains("bao nhieu chiec");

            bool hasMentionedProduct =
                parsedIntent.MentionedProducts != null &&
                parsedIntent.MentionedProducts.Count > 0;

            bool looksLikeSpecificModelPhrase =
                Regex.IsMatch(
                    text,
                    @"\b(vision|air blade|freego|latte|grande|vario|future|wave|sirius|impulse|burgman|zip|attila)\b",
                    RegexOptions.IgnoreCase);

            return hasLookupKeyword && (hasMentionedProduct || looksLikeSpecificModelPhrase);
        }

        public static bool LooksLikeLookupFollowUp(string message)
        {
            if (string.IsNullOrWhiteSpace(message))
                return false;

            var text = message.Trim().ToLowerInvariant();

            return
                text.Contains("còn hàng") ||
                text.Contains("con hang") ||
                text.Contains("còn không") ||
                text.Contains("con khong") ||
                text.Contains("còn không vậy") ||
                text.Contains("con khong vay") ||
                text.Contains("còn ko") ||
                text.Contains("con ko") ||
                text.Contains("hết hàng") ||
                text.Contains("het hang") ||
                text.Contains("tồn kho") ||
                text.Contains("ton kho") ||
                text.Contains("còn mấy chiếc") ||
                text.Contains("con may chiec") ||
                text.Contains("bao nhiêu chiếc") ||
                text.Contains("bao nhieu chiec") ||
                text.Contains("số lượng còn") ||
                text.Contains("so luong con") ||
                text.Contains("thông tin") ||
                text.Contains("thong tin") ||
                text.Contains("chi tiết") ||
                text.Contains("chi tiet") ||
                text.Contains("tư vấn") ||
                text.Contains("tu van") ||
                text.Contains("phù hợp") ||
                text.Contains("phu hop") ||
                text.Contains("đi làm") ||
                text.Contains("di lam") ||
                text.Contains("đi học") ||
                text.Contains("di hoc") ||
                text.Contains("cốp rộng") ||
                text.Contains("cop rong") ||
                text.Contains("tiết kiệm xăng") ||
                text.Contains("tiet kiem xang") ||
                text.Contains("hao xăng") ||
                text.Contains("hao xang") ||
                text.Contains("dễ đi") ||
                text.Contains("de di") ||
                text.Contains("dễ chống chân") ||
                text.Contains("de chong chan") ||
                text.Contains("yên thấp") ||
                text.Contains("yen thap") ||
                text.Contains("xe này") ||
                text.Contains("xe nay") ||
                text.Contains("xe đó") ||
                text.Contains("xe do") ||
                text.Contains("xe trên") ||
                text.Contains("xe tren") ||
                text.Contains("mẫu này") ||
                text.Contains("mau nay") ||
                text.Contains("mẫu đó") ||
                text.Contains("mau do") ||
                text.Contains("mẫu trên") ||
                text.Contains("mau tren") ||
                // Brand lookup patterns
                text.Contains("của hãng nào") ||
                text.Contains("cua hang nao") ||
                text.Contains("của hãng") ||
                text.Contains("cua hang") ||
                text.Contains("hãng nào") ||
                text.Contains("hang nao") ||
                text.Contains("thuộc hãng nào") ||
                text.Contains("thuoc hang nao") ||
                text.Contains("của thương hiệu nào") ||
                text.Contains("cua thuong hieu nao");
        }
    }
}
