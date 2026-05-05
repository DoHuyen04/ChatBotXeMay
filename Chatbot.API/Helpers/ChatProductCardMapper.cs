using Chatbot.API.Models.Responses;
using Chatbot.API.Models.ToolApi;

namespace Chatbot.API.Helpers
{
    public static class ChatProductCardMapper
    {
        public static ChatProductCard Map(ProductSummaryDto product)
        {
            return new ChatProductCard
            {
                Id = product.Id,
                Ten = product.Ten,
                Slug = product.Slug,
                Gia = product.Gia,
                SoLuong = product.SoLuong,
                CC = product.CC?.ToString(),
                ImageUrl = product.ImageUrl,
                ProductUrl = BuildProductUrl(product),
                ThuongHieu = product.ThuongHieu,
                Loai = product.Loai
            };
        }

        public static List<ChatProductCard> MapMany(IEnumerable<ProductSummaryDto> products, int take = 4)
        {
            return products
                .Where(x => x != null)
                .Take(take)
                .Select(Map)
                .ToList();
        }

        public static List<ProductSummaryDto> FilterMentionedInReply(
            IEnumerable<ProductSummaryDto> products,
            string? reply,
            int take = 4)
        {
            var productList = products
                .Where(x => x != null)
                .ToList();

            if (productList.Count == 0)
                return new List<ProductSummaryDto>();

            if (string.IsNullOrWhiteSpace(reply))
                return new List<ProductSummaryDto>();

            var normalizedReply = NormalizeForMatch(reply);

            var mentioned = productList
                .Where(x => !string.IsNullOrWhiteSpace(x.Ten))
                .Where(x => normalizedReply.Contains(NormalizeForMatch(x.Ten), StringComparison.OrdinalIgnoreCase))
                .Take(take)
                .ToList();

            return mentioned;
        }

        public static List<ChatProductCard> FilterMentionedCardsInReply(
            IEnumerable<ChatProductCard> products,
            string? reply,
            int take = 4)
        {
            var productList = products
                .Where(x => x != null)
                .ToList();

            if (productList.Count == 0)
                return new List<ChatProductCard>();

            if (string.IsNullOrWhiteSpace(reply))
                return new List<ChatProductCard>();

            var normalizedReply = NormalizeForMatch(reply);

            return productList
                .Where(x => !string.IsNullOrWhiteSpace(x.Ten))
                .Where(x => normalizedReply.Contains(NormalizeForMatch(x.Ten), StringComparison.OrdinalIgnoreCase))
                .DistinctBy(x => x.Id > 0
                    ? $"id:{x.Id}"
                    : $"name:{x.Ten.Trim().ToUpperInvariant()}")
                .Take(take)
                .ToList();
        }

        public static string? BuildProductUrl(ProductSummaryDto product)
        {
            if (!string.IsNullOrWhiteSpace(product.Slug))
                return $"/SanPham/Details?slug={Uri.EscapeDataString(product.Slug.Trim())}";

            return product.Id > 0
                ? $"/SanPham/Details?id={product.Id}"
                : null;
        }

        private static string NormalizeForMatch(string value)
        {
            return string.Join(
                " ",
                (value ?? string.Empty)
                    .Trim()
                    .ToLowerInvariant()
                    .Split(' ', StringSplitOptions.RemoveEmptyEntries));
        }
    }
}
