using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Chatbot.API.Helpers
{
    public static class HumanSupportHelper
    {
        public const string TelegramQuickAction = "Gap nhan vien";

        private const string KeywordConfigRelativePath = "config/human-support-keywords.json";

        private static readonly Lazy<IReadOnlyList<string>> KeywordConfig = new(LoadHumanSupportKeywords);

        public static IReadOnlyList<string> HumanSupportKeywords => KeywordConfig.Value;

        public static bool LooksLikeHumanSupportOrAfterSalesRequest(string? message)
        {
            return ContainsHumanSupportKeyword(message);
        }

        public static bool ShouldSuggestHumanSupport(string? message, string? replyText)
        {
            var text = NormalizeText($"{message} {replyText}");

            return HumanSupportKeywords.Any(k => text.Contains(k, StringComparison.Ordinal));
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
            {
                return string.Empty;
            }

            var normalized = value.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(normalized.Length);

            foreach (var c in normalized)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                {
                    sb.Append(c);
                }
            }

            return sb
                .ToString()
                .Normalize(NormalizationForm.FormC)
                .Replace('\u0111', 'd')
                .Replace('\u0110', 'd');
        }

        private static bool ContainsHumanSupportKeyword(string? message)
        {
            var text = NormalizeText(message);

            return HumanSupportKeywords.Any(k => text.Contains(k, StringComparison.Ordinal));
        }

        private static IReadOnlyList<string> LoadHumanSupportKeywords()
        {
            var path = FindKeywordConfigPath();
            if (path == null)
            {
                throw new FileNotFoundException(
                    "Cannot find shared human support keyword config.",
                    "human-support-keywords.json");
            }

            var json = File.ReadAllText(path);
            var keywords = JsonSerializer.Deserialize<string[]>(json) ?? Array.Empty<string>();

            return keywords
                .Select(NormalizeText)
                .Where(k => !string.IsNullOrWhiteSpace(k))
                .Distinct(StringComparer.Ordinal)
                .ToArray();
        }

        private static string? FindKeywordConfigPath()
        {
            var directCandidates = new[]
            {
                Path.Combine(AppContext.BaseDirectory, KeywordConfigRelativePath),
                Path.Combine(Environment.CurrentDirectory, KeywordConfigRelativePath),
                Path.Combine(Environment.CurrentDirectory, "WebBanXeMay", "wwwroot", KeywordConfigRelativePath)
            };

            foreach (var candidate in directCandidates)
            {
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }

            foreach (var root in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
            {
                var directory = new DirectoryInfo(root);
                while (directory != null)
                {
                    var candidate = Path.Combine(directory.FullName, "WebBanXeMay", "wwwroot", KeywordConfigRelativePath);
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }

                    directory = directory.Parent;
                }
            }

            return null;
        }
    }
}
