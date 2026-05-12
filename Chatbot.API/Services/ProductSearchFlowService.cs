using System.Text;
using Chatbot.API.Helpers;
using Chatbot.API.Models.Intent;
using Chatbot.API.Models.Responses;
using Chatbot.API.Models.ToolApi;
using Chatbot.API.Services.Interfaces;
using Chatbot.API.Tools;
namespace Chatbot.API.Services
{
    public class ProductSearchFlowService : IProductSearchFlowService
    {
        private static readonly string[] KnownBrands = { "Honda", "Yamaha", "Suzuki", "SYM", "Piaggio" };

        private readonly IWebBanXeMayToolClient _toolClient;
        private readonly IConversationPreferenceService _conversationPreferenceService;
        private readonly IProductRecommendationService _productRecommendationService;
        private readonly ILogger<ProductSearchFlowService> _logger;
        private readonly IReplyStyleService _replyStyleService;

        public ProductSearchFlowService(
     IWebBanXeMayToolClient toolClient,
     IConversationPreferenceService conversationPreferenceService,
     IProductRecommendationService productRecommendationService,
     IReplyStyleService replyStyleService,
     ILogger<ProductSearchFlowService> logger)
        {
            _toolClient = toolClient;
            _conversationPreferenceService = conversationPreferenceService;
            _productRecommendationService = productRecommendationService;
            _replyStyleService = replyStyleService;
            _logger = logger;
        }
        public async Task<ChatResponse?> HandleAsync(
     string conversationId,
     string normalizedMessage,
     ParsedIntent intent,
     CustomerPreferenceProfile profile)
        {
            ApplyRankingSignalFromText(normalizedMessage, intent);
            if (LooksLikeHighStockQuestion(normalizedMessage))
            {
                return await HandleHighStockQuestionAsync(
                    conversationId,
                    intent);
            }
            if (intent.IsProductRankingQuery)
            {
                return await HandleProductRankingQueryAsync(
                    conversationId,
                    normalizedMessage,
                    intent);
            }

            static HashSet<string> BuildExcludedBrands(ParsedIntent currentIntent, CustomerPreferenceProfile currentProfile)
            {
                var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (var brand in currentIntent.ExcludedBrands)
                {
                    if (!string.IsNullOrWhiteSpace(brand))
                        excluded.Add(brand.Trim());
                }

                foreach (var brand in currentProfile.ExcludedBrands)
                {
                    if (!string.IsNullOrWhiteSpace(brand))
                        excluded.Add(brand.Trim());
                }

                return excluded;
            }

            static HashSet<string> BuildExcludedCategories(ParsedIntent currentIntent, CustomerPreferenceProfile currentProfile)
            {
                var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (var category in currentIntent.ExcludedCategories)
                {
                    if (!string.IsNullOrWhiteSpace(category))
                        excluded.Add(category.Trim());
                }

                foreach (var category in currentProfile.ExcludedCategories)
                {
                    if (!string.IsNullOrWhiteSpace(category))
                        excluded.Add(category.Trim());
                }

                return excluded;
            }

            static List<ProductSummaryDto> ApplyStrictExclusions(
                IEnumerable<ProductSummaryDto> products,
                HashSet<string> excludedBrands,
                HashSet<string> excludedCategories)
            {
                var filtered = products
                    .Where(x => x != null)
                    .Where(x => !excludedBrands.Contains(x.ThuongHieu?.Trim() ?? string.Empty))
                    .ToList();

                if (excludedCategories.Count == 0)
                    return filtered;

                return filtered
                    .Where(x => !excludedCategories.Contains(x.Loai?.Trim() ?? string.Empty))
                    .ToList();
            }

            bool explicitListSearch =
    intent.IsProductSearch ||
    string.Equals(intent.IntentType, "product_search", StringComparison.OrdinalIgnoreCase);
            var currentText = NormalizeText(normalizedMessage);

            if (AsksBrandInventory(currentText) && string.IsNullOrWhiteSpace(intent.Brand))
            {
                return await BuildBrandInventoryReplyAsync(conversationId);
            }
            var excludedBrands = explicitListSearch &&
                     !MessageHasExplicitNegativeBrand(normalizedMessage) &&
                     !intent.ExcludedBrands.Any()
    ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    : BuildExcludedBrands(intent, profile);

            var excludedCategories = explicitListSearch && !MessageHasExplicitNegativeCategory(normalizedMessage)
                ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                : BuildExcludedCategories(intent, profile);

            var hasIntentBrandExclusions = intent.ExcludedBrands.Any();


            bool hasSearchSignals =
                intent.IsProductSearch ||
                intent.PriceMin.HasValue ||
                intent.PriceMax.HasValue ||
                intent.TargetPrice.HasValue ||
                !string.IsNullOrWhiteSpace(intent.Brand) ||
                !string.IsNullOrWhiteSpace(intent.Category) ||
                intent.ExcludedBrands.Any() ||
                intent.ExcludedCategories.Any() ||
                intent.ExcludedProducts.Any();

            if (!hasSearchSignals)
            {
                return null;
            }

            bool currentMessageHasCategory = MessageHasExplicitCategory(normalizedMessage);
            bool currentMessageHasBrand = MessageHasExplicitBrand(normalizedMessage);

            var effectiveBrand = !string.IsNullOrWhiteSpace(intent.Brand)
     ? intent.Brand
     : explicitListSearch
         ? null
         : currentMessageHasCategory && !currentMessageHasBrand
             ? null
             : profile.PreferredBrand;

            var effectiveCategory = !string.IsNullOrWhiteSpace(intent.Category)
                ? intent.Category
                : explicitListSearch
                    ? null
                    : profile.PreferredCategory;

            if (ProductExclusionHelper.IsBrandExcludedByIntentOrProfile(effectiveBrand, intent, profile))
            {
                effectiveBrand = null;
            }

            if (ProductExclusionHelper.IsCategoryExcludedByIntentOrProfile(effectiveCategory, intent, profile))
            {
                effectiveCategory = null;
            }
            bool shouldCarryProfileBudget =
      profile.HasActiveRecommendationContext &&
      !intent.PriceMin.HasValue &&
      !intent.PriceMax.HasValue &&
      !intent.TargetPrice.HasValue &&
      (
          intent.IsFollowUp ||
          currentMessageHasBrand ||
          currentMessageHasCategory ||
          string.Equals(intent.FollowUpType, "none", StringComparison.OrdinalIgnoreCase)
      );
            var effectiveMinPrice = intent.PriceMin ?? (shouldCarryProfileBudget ? profile.PriceMin : null);
            var effectiveMaxPrice = intent.PriceMax ?? (shouldCarryProfileBudget ? profile.PriceMax : null);
            var effectiveFilterType = intent.FilterType != PriceFilterType.None
    ? intent.FilterType
    : shouldCarryProfileBudget
        ? profile.FilterType
        : PriceFilterType.None;
            _logger.LogInformation(
    "ProductSearch effective filters. ConversationId: {ConversationId}, Brand: {Brand}, Category: {Category}, MinPrice: {MinPrice}, MaxPrice: {MaxPrice}, IntentType: {IntentType}, FilterType: {FilterType}",
    conversationId,
    effectiveBrand,
    effectiveCategory,
    effectiveMinPrice,
    effectiveMaxPrice,
    intent.IntentType,
   effectiveFilterType);
            bool isGeneralListRequest =
    string.IsNullOrWhiteSpace(effectiveBrand) &&
    string.IsNullOrWhiteSpace(effectiveCategory) &&
    !effectiveMinPrice.HasValue &&
    !effectiveMaxPrice.HasValue &&
    !intent.TargetPrice.HasValue &&
    LooksLikeGeneralProductListRequest(normalizedMessage);

            if (isGeneralListRequest)
            {
                var generalResult = await _toolClient.GetProductsByFiltersAsync(
     brand: null,
     minPrice: null,
     maxPrice: null,
     category: null,
     take: 200);
                var generalItems = generalResult?.Items?
                    .Where(x => x != null)
                    .ToList() ?? new List<ProductSummaryDto>();
                var visibleItems = PickCatalogHighlights(generalItems, take: 5);
                var totalCount = ResolveCount(generalResult);

                await SaveSearchContextAsync(conversationId, visibleItems, intent);

                return new ChatResponse
                {
                    Success = true,
                    ConversationId = conversationId,
                    UsedAI = false,
                    UsedTool = ToolNames.GetProductsByFilters,
                    Reply =
                        $"Hiện shop có khoảng {totalCount} mẫu xe trong hệ thống, gồm nhiều nhóm như xe ga, xe số và côn tay. " +
                        "Mình lấy trước vài mẫu dễ tham khảo, cân bằng giữa phổ biến, dễ đi và nhiều tầm giá:",
                    Products = visibleItems.Select(MapToCard).ToList()
                };
               
            }
            ProductSearchResponseDto? result;

            // Ưu tiên gọi đúng tool theo độ đặc hiệu
            if (!string.IsNullOrWhiteSpace(effectiveBrand) &&
                effectiveMaxPrice.HasValue &&
                !effectiveMinPrice.HasValue)
            {
                result = await _toolClient.GetProductsByBrandAndPriceAsync(
                    effectiveBrand,
                    effectiveMaxPrice.Value,
                    effectiveCategory,
                    10);
            }
            else if (!string.IsNullOrWhiteSpace(effectiveBrand) ||
                     !string.IsNullOrWhiteSpace(effectiveCategory) ||
                     effectiveMinPrice.HasValue ||
                     effectiveMaxPrice.HasValue)
            {
                result = await _toolClient.GetProductsByFiltersAsync(
                    effectiveBrand,
                    effectiveMinPrice,
                    effectiveMaxPrice,
                    effectiveCategory,
                    10);
            }
            else
            {
                result = await _toolClient.SearchProductsAsync(normalizedMessage, 10);
            }

            var items = result?.Items?
                .Where(x => x != null)
                .ToList() ?? new List<ProductSummaryDto>();
            bool isCategoryCatalogRequest =
    explicitListSearch &&
    !string.IsNullOrWhiteSpace(effectiveCategory) &&
    string.IsNullOrWhiteSpace(effectiveBrand) &&
    !effectiveMinPrice.HasValue &&
    !effectiveMaxPrice.HasValue &&
    !intent.TargetPrice.HasValue;

            if (isCategoryCatalogRequest)
            {
                var categoryTotalCount = items.Count;
                var visibleItems = PickCategoryHighlights(items, effectiveCategory, take: 5);

                await SaveSearchContextAsync(conversationId, visibleItems, intent);

                return new ChatResponse
                {
                    Success = true,
                    ConversationId = conversationId,
                    UsedAI = false,
                    UsedTool = ToolNames.GetProductsByFilters,
                    Reply =
                       $"Hiện shop có khoảng {categoryTotalCount} mẫu thuộc nhóm {DisplayCategory(effectiveCategory)}. " +
                        "Mình lấy trước vài mẫu nổi bật, dễ tham khảo ở nhiều tầm giá:",
                    Products = visibleItems.Select(MapToCard).ToList()
                };
            }
            bool isBrandCatalogRequest =
    explicitListSearch &&
    !string.IsNullOrWhiteSpace(effectiveBrand) &&
    !effectiveMinPrice.HasValue &&
    !effectiveMaxPrice.HasValue &&
    !intent.TargetPrice.HasValue;

            var brandTotalCount = items.Count;

            if (isBrandCatalogRequest)
            {
                var visibleItems = PickBrandHighlights(items, effectiveBrand, take: 5);

                await SaveSearchContextAsync(conversationId, visibleItems, intent);

                return new ChatResponse
                {
                    Success = true,
                    ConversationId = conversationId,
                    UsedAI = false,
                    UsedTool = ToolNames.GetProductsByFilters,
                    Reply =
                      $"Hiện shop có khoảng {brandTotalCount} mẫu xe thuộc hãng  {effectiveBrand}. " +
                        "Mình lấy trước vài mẫu nổi bật, dễ tham khảo ở nhiều tầm giá:",
                    Products = visibleItems.Select(MapToCard).ToList()
                };
            }
            items = explicitListSearch
     ? ApplyExplicitSearchExclusions(items, excludedBrands, excludedCategories)
     : ProductExclusionHelper.ApplyExclusions(items, intent, profile);

            items = ApplyStrictExclusions(items, excludedBrands, excludedCategories);

            if (items.Count == 0)
            {
                var nearMatches = new List<ProductSummaryDto>();

                if (!hasIntentBrandExclusions)
                {
                    nearMatches = await FindNearMatchProductsAsync(
                        effectiveBrand,
                        effectiveCategory,
                        effectiveMinPrice,
                        effectiveMaxPrice,
                        normalizedMessage);
                    nearMatches = explicitListSearch
     ? ApplyExplicitSearchExclusions(nearMatches, excludedBrands, excludedCategories)
     : ProductExclusionHelper.ApplyExclusions(nearMatches, intent, profile);

                    nearMatches = ApplyStrictExclusions(nearMatches, excludedBrands, excludedCategories);
                }

                return new ChatResponse
                {
                    Success = true,
                    ConversationId = conversationId,
                    UsedAI = false,
                    UsedTool = ResolveToolName(effectiveBrand, effectiveCategory, effectiveMinPrice, effectiveMaxPrice),
                    Reply = _replyStyleService.BuildSearchEmptyReply(
    intent,
    effectiveBrand,
    effectiveCategory,
    effectiveMinPrice,
    effectiveMaxPrice,
    nearMatches),
                    Products = nearMatches.Take(4).Select(MapToCard).ToList()
                };
            }

            await SaveSearchContextAsync(conversationId, items, intent);

            items = ApplyStrictExclusions(items, excludedBrands, excludedCategories);

            return new ChatResponse
            {
                Success = true,
                ConversationId = conversationId,
                UsedAI = false,
                UsedTool = ResolveToolName(effectiveBrand, effectiveCategory, effectiveMinPrice, effectiveMaxPrice),
                Reply = _replyStyleService.BuildSearchReply(
    items,
    intent,
    effectiveBrand,
    effectiveCategory,
    effectiveMinPrice,
    effectiveMaxPrice,
    item => BuildShortReason(item, intent, effectiveBrand, effectiveCategory, _productRecommendationService)),
                Products = items.Take(5).Select(MapToCard).ToList()
            };
        }
        private static void ApplyRankingSignalFromText(string message, ParsedIntent intent)
        {
            if (intent == null || string.IsNullOrWhiteSpace(message))
                return;

            var text = NormalizeText(message);

            bool asksCheapest =
                text.Contains("xe re nhat") ||
                text.Contains("mau re nhat") ||
                text.Contains("re nhat") ||
                text.Contains("gia re nhat") ||
                text.Contains("gia thap nhat") ||
                text.Contains("thap nhat");

            bool asksMostExpensive =
                text.Contains("xe dat nhat") ||
                text.Contains("mau dat nhat") ||
                text.Contains("dat nhat") ||
                text.Contains("gia cao nhat") ||
                text.Contains("cao nhat") ||
                text.Contains("mac nhat");

            if (!asksCheapest && !asksMostExpensive)
                return;

            intent.IsProductRankingQuery = true;
            intent.ProductRankingType = asksCheapest ? "min_price" : "max_price";

            intent.IntentType = "product_search";
            intent.RouteFlow = ChatFlowType.ProductSearch;
            intent.IsProductSearch = true;

            intent.IsDirectProductLookup = false;
            intent.IsOpenRecommendation = false;
            intent.IsFollowUp = false;
            intent.FollowUpType = null;
            intent.LookupField = null;
            intent.LookupTargetType = "catalog_ranking";
        }

        private async Task<ChatResponse> HandleProductRankingQueryAsync(
            string conversationId,
            string normalizedMessage,
            ParsedIntent intent)
        {
            var result = await _toolClient.GetProductsByFiltersAsync(
                brand: null,
                minPrice: null,
                maxPrice: null,
                category: null,
                take: 200);

            var items = result?.Items?
                .Where(x => x != null && x.Gia > 0)
                .ToList() ?? new List<ProductSummaryDto>();

            if (items.Count == 0)
            {
                return new ChatResponse
                {
                    Success = true,
                    ConversationId = conversationId,
                    UsedAI = false,
                    UsedTool = ToolNames.GetProductsByFilters,
                    Reply = "Hiện mình chưa lấy được dữ liệu giá xe trong hệ thống.",
                    Products = new List<ChatProductCard>()
                };
            }

            bool asksCheapest = string.Equals(
                intent.ProductRankingType,
                "min_price",
                StringComparison.OrdinalIgnoreCase);

            var selected = asksCheapest
                ? items.OrderBy(x => x.Gia).Take(5).ToList()
                : items.OrderByDescending(x => x.Gia).Take(5).ToList();

            await SaveSearchContextAsync(conversationId, selected, intent);

            var reply = asksCheapest
                ? "Đây là một số mẫu xe rẻ nhất hiện có trong shop:"
                : "Đây là một số mẫu xe đắt nhất hiện có trong shop:";

            return new ChatResponse
            {
                Success = true,
                ConversationId = conversationId,
                UsedAI = false,
                UsedTool = ToolNames.GetProductsByFilters,
                Reply = reply,
                Products = selected.Select(MapToCard).ToList()
            };
        }
        private async Task SaveSearchContextAsync(
            string conversationId,
            List<ProductSummaryDto> items,
            ParsedIntent intent)
        {
            var latestProfile = await _conversationPreferenceService.GetAsync(conversationId);

            latestProfile.LastSearchProductNames = items
                .Select(x => x.Ten)
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            latestProfile.LastSearchProductIds = items
                .Select(x => x.Id)
                .Distinct()
                .ToList();

            latestProfile.ActiveFlow = ChatFlowType.ProductSearch;
            latestProfile.UpdatedAtUtc = DateTime.UtcNow;
            await _conversationPreferenceService.SetBaseRecommendedProductsAsync(
    conversationId,
    items.Take(5).ToList());

            await _conversationPreferenceService.UpdateCurrentRecommendedProductsAsync(
                conversationId,
                items.Take(5).ToList(),
                "search");
        }
        private async Task<List<ProductSummaryDto>> FindNearMatchProductsAsync(
     string? brand,
     string? category,
     decimal? minPrice,
     decimal? maxPrice,
     string normalizedMessage)
        {
            decimal? relaxedMin = minPrice;
            decimal? relaxedMax = maxPrice;

            if (maxPrice.HasValue)
                relaxedMax = maxPrice.Value + 5_000_000m;

            if (minPrice.HasValue)
                relaxedMin = Math.Max(0, minPrice.Value - 5_000_000m);

            ProductSearchResponseDto? result;

            // Bước 1: giữ nguyên brand + category, chỉ nới giá
            if (!string.IsNullOrWhiteSpace(brand) ||
                !string.IsNullOrWhiteSpace(category) ||
                relaxedMin.HasValue ||
                relaxedMax.HasValue)
            {
                result = await _toolClient.GetProductsByFiltersAsync(
                    brand,
                    relaxedMin,
                    relaxedMax,
                    category,
                    5);

                var items = result?.Items?
                    .Where(x => x != null)
                    .Take(5)
                    .ToList() ?? new List<ProductSummaryDto>();

                if (items.Count > 0)
                    return items;
            }

            // Bước 2: nếu có category mà quá chặt thì bỏ category, giữ brand + giá
            if (!string.IsNullOrWhiteSpace(category))
            {
                result = await _toolClient.GetProductsByFiltersAsync(
                    brand,
                    relaxedMin,
                    relaxedMax,
                    null,
                    5);

                var items = result?.Items?
                    .Where(x => x != null)
                    .Take(5)
                    .ToList() ?? new List<ProductSummaryDto>();

                if (items.Count > 0)
                    return items;
            }

            // Bước 3: nếu vẫn không có mà có brand thì giữ brand, nới giá thêm
            if (!string.IsNullOrWhiteSpace(brand))
            {
                decimal? moreRelaxedMin = relaxedMin.HasValue
    ? Math.Max(0, relaxedMin.Value - 3_000_000m)
    : (decimal?)null;

                decimal? moreRelaxedMax = relaxedMax.HasValue
                    ? relaxedMax.Value + 3_000_000m
                    : (decimal?)null;
                result = await _toolClient.GetProductsByFiltersAsync(
                    brand,
                    moreRelaxedMin,
                    moreRelaxedMax,
                    null,
                    5);

                var items = result?.Items?
                    .Where(x => x != null)
                    .Take(5)
                    .ToList() ?? new List<ProductSummaryDto>();

                if (items.Count > 0)
                    return items;
            }

            // Bước 4: fallback cuối cùng
            result = await _toolClient.SearchProductsAsync(normalizedMessage, 5);

            return result?.Items?
                .Where(x => x != null)
                .Take(5)
                .ToList() ?? new List<ProductSummaryDto>();
        }
        private static List<ProductSummaryDto> PickCatalogHighlights(
    IEnumerable<ProductSummaryDto> products,
    int take)
        {
            var items = products
                .Where(x => x != null)
                .Where(x => !string.IsNullOrWhiteSpace(x.Ten))
                .ToList();
            var preferredNames = new[]
 {
    "Honda Vision",
    "Yamaha Grande",
    "Honda Air Blade",
    "Honda Future",
    "Suzuki Address 110",
    "Piaggio Liberty 125",
    "Yamaha Janus",
    "Yamaha Latte",
    "Honda Winner X",
    "Yamaha Exciter"
};

            var selected = new List<ProductSummaryDto>();

            foreach (var name in preferredNames)
            {
                var match = items.FirstOrDefault(x =>
                    string.Equals(x.Ten, name, StringComparison.OrdinalIgnoreCase));

                if (match != null && selected.All(x => x.Id != match.Id))
                    selected.Add(match);

                if (selected.Count >= take)
                    return selected;
            }

            var fallback = items
                .OrderByDescending(x => x.SoLuong)
                .ThenByDescending(x => x.Gia)
                .ToList();

            foreach (var item in fallback)
            {
                if (selected.All(x => x.Id != item.Id))
                    selected.Add(item);

                if (selected.Count >= take)
                    break;
            }

            return selected;
        }
        private static string ResolveToolName(
            string? brand,
            string? category,
            decimal? minPrice,
            decimal? maxPrice)
        {
            if (!string.IsNullOrWhiteSpace(brand) && maxPrice.HasValue && !minPrice.HasValue)
            {
                return ToolNames.GetProductsByBrandAndPrice;
            }

            if (!string.IsNullOrWhiteSpace(brand) ||
                !string.IsNullOrWhiteSpace(category) ||
                minPrice.HasValue ||
                maxPrice.HasValue)
            {
                return ToolNames.GetProductsByFilters;
            }

            return ToolNames.SearchProducts;
        }

        private static string BuildShortReason(
    ProductSummaryDto item,
    ParsedIntent intent,
    string? brand,
    string? category,
    IProductRecommendationService productRecommendationService)
        {
            var name = item.Ten ?? string.Empty;
            var normalizedName = NormalizeText(name);
            var normalizedCategory = NormalizeCategory(!string.IsNullOrWhiteSpace(item.Loai) ? item.Loai : category);
            var price = item.Gia;

            if (normalizedCategory == "con tay")
            {
                return PickReasonByName(name,
                    "hợp nếu bạn thích xe côn tay thể thao và cảm giác lái chủ động",
                    "kiểu dáng cá tính, phù hợp với nhu cầu đi xe mạnh hơn",
                    "đáng cân nhắc nếu bạn muốn một mẫu côn tay trong tầm giá này");
            }

            if (normalizedCategory == "xe ga")
            {
                return PickReasonByName(name,
                    "tiện đi phố, dễ dùng và phù hợp đi lại hằng ngày",
                    "thoải mái khi chạy trong đô thị, không cần thao tác nhiều",
                    "gọn gàng, dễ sử dụng và hợp nhu cầu di chuyển thường xuyên");
            }

            if (normalizedCategory == "xe so")
            {
                return PickReasonByName(name,
                    "dễ đi, bền và chi phí sử dụng hợp lý",
                    "thực dụng, dễ bảo dưỡng và hợp đi lại hằng ngày",
                    "phù hợp nếu bạn muốn xe tiết kiệm, dễ dùng lâu dài");
            }

            if (ContainsAny(normalizedName, "smash", "wave", "sirius", "jupiter", "elegant"))
                return "giá dễ tiếp cận, phù hợp đi học hoặc di chuyển hằng ngày";

            if (ContainsAny(normalizedName, "address", "vision", "freego", "janus", "latte", "impulse"))
                return "gọn nhẹ, dễ đi và phù hợp sử dụng trong thành phố";

            if (ContainsAny(normalizedName, "air blade", "pcx", "sh", "lead"))
                return "thoải mái hơn khi đi phố và phù hợp nếu bạn cần tiện ích hằng ngày";

            if (ContainsAny(normalizedName, "gd110", "axelo", "future"))
                return "thực dụng, dễ bảo dưỡng và hợp dùng lâu dài";

            if (ContainsAny(normalizedName, "winner", "exciter", "raider"))
                return "thiết kế thể thao, phù hợp nếu bạn thích cảm giác lái mạnh mẽ";

            if (price > 0 && price < 25_000_000)
                return "giá rẻ, phù hợp nếu bạn muốn tiết kiệm chi phí";

            if (price > 0 && price < 40_000_000)
                return "mức giá hợp lý, cân bằng giữa chi phí và nhu cầu sử dụng";

            if (!string.IsNullOrWhiteSpace(brand))
                return $"một lựa chọn đáng tham khảo trong nhóm {brand}";

            return "một lựa chọn đáng tham khảo trong nhóm này";
        }
        private static string NormalizeCategory(string? category)
        {
            var text = NormalizeText(category);

            if (text.Contains("ga"))
                return "xe ga";

            if (text.Contains("so"))
                return "xe so";

            if (text.Contains("con"))
                return "con tay";

            return text;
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

        private static string PickReasonByName(string? productName, params string[] reasons)
        {
            if (reasons == null || reasons.Length == 0)
                return "là mẫu khá sát với bộ lọc hiện tại";

            var name = productName ?? string.Empty;
            var index = Math.Abs(name.GetHashCode()) % reasons.Length;

            return reasons[index];
        }
        private static bool LooksLikeGeneralProductListRequest(string text)
        {
            text = NormalizeText(text);

            return ContainsAny(text,
                "shop co nhung xe gi",
                "shop co nhung xe nao",
                "shop co xe gi",
                "shop co xe nao",
                "shop ban xe gi",
                "shop ban nhung xe gi",

                "cua hang co nhung xe gi",
                "cua hang co nhung xe nao",
                "cua hang co xe gi",
                "cua hang co xe nao",
                "cua hang ban xe gi",

                "ben minh co nhung xe gi",
                "ben minh co nhung xe nao",
                "ben minh co xe gi",
                "ben minh co xe nao",
                "ben minh ban xe gi",
                "ben minh ban nhung xe gi",

                "co nhung xe gi",
                "co nhung xe nao",
                "co xe gi",
                "co xe nao",

                "liet ke xe",
                "danh sach xe",
                "tat ca xe",
                "toan bo xe",
                "cho xem xe",
                "xem cac xe",
                "xem danh sach xe");
        }
        private static bool MessageHasExplicitCategory(string message)
        {
            var text = NormalizeText(message);

            return text.Contains("xe so") ||
                   text.Contains("xe ga") ||
                   text.Contains("con tay") ||
                   text.Contains("tay ga");
        }

        private static bool MessageHasExplicitBrand(string message)
        {
            var text = NormalizeText(message);

            return text.Contains("honda") ||
                   text.Contains("yamaha") ||
                   text.Contains("suzuki") ||
                   text.Contains("sym") ||
                   text.Contains("piaggio");
        }
        private static ChatProductCard MapToCard(ProductSummaryDto product)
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
                ProductUrl = ChatProductCardMapper.BuildProductUrl(product),
                ThuongHieu = product.ThuongHieu,
                Loai = product.Loai
            };
        }
        private static bool IsExplicitListSearch(string message)
        {
            var text = NormalizeText(message);

            bool hasListVerb =
                text.Contains("dua ra") ||
                text.Contains("liet ke") ||
                text.Contains("ke ra") ||
                text.Contains("danh sach") ||
                text.Contains("shop co") ||
                text.Contains("cua hang co") ||
                text.Contains("co nhung xe nao") ||
                text.Contains("co xe nao") ||
                text.Contains("nhung xe nao") ||
                text.Contains("tat ca xe") ||
                text.Contains("toan bo xe");

            bool hasVehicleSignal =
                text.Contains("xe") ||
                text.Contains("mau") ||
                text.Contains("san pham");

            return hasListVerb && hasVehicleSignal;
        }
        private static bool MessageHasExplicitNegativeBrand(string message)
        {
            var text = NormalizeText(message);

            return text.Contains("khong honda") ||
                   text.Contains("khong yamaha") ||
                   text.Contains("khong suzuki") ||
                   text.Contains("khong sym") ||
                   text.Contains("khong piaggio") ||
                   text.Contains("khong thich honda") ||
                   text.Contains("khong thich yamaha") ||
                   text.Contains("khong thich suzuki") ||
                   text.Contains("khong thich sym") ||
                   text.Contains("khong thich piaggio") ||
                   text.Contains("tru honda") ||
                   text.Contains("tru yamaha") ||
                   text.Contains("tru suzuki") ||
                   text.Contains("tru sym") ||
                   text.Contains("tru piaggio");
        }

        private static bool MessageHasExplicitNegativeCategory(string message)
        {
            var text = NormalizeText(message);

            return text.Contains("khong xe ga") ||
                   text.Contains("khong thich xe ga") ||
                   text.Contains("khong xe so") ||
                   text.Contains("khong thich xe so") ||
                   text.Contains("khong con tay") ||
                   text.Contains("khong thich con tay");
        }
        private static List<ProductSummaryDto> ApplyExplicitSearchExclusions(
    IEnumerable<ProductSummaryDto> products,
    HashSet<string> excludedBrands,
    HashSet<string> excludedCategories)
        {
            var items = products
                .Where(x => x != null)
                .ToList();

            if (excludedBrands.Count > 0)
            {
                items = items
                    .Where(x => !excludedBrands.Contains(x.ThuongHieu?.Trim() ?? string.Empty))
                    .ToList();
            }

            if (excludedCategories.Count > 0)
            {
                items = items
                    .Where(x => !excludedCategories.Contains(x.Loai?.Trim() ?? string.Empty))
                    .ToList();
            }

            return items;
        }

        private async Task<ChatResponse> HandleProductCountQueryAsync(
            string conversationId,
            string normalizedMessage,
            ParsedIntent intent,
            CustomerPreferenceProfile profile)
        {
            var text = NormalizeText(normalizedMessage);
            var brand = !string.IsNullOrWhiteSpace(intent.Brand)
                ? intent.Brand
                : LooksLikeWholeShopCount(text)
                    ? null
                    : profile?.PreferredBrand;

            if (AsksBrandInventory(text) && string.IsNullOrWhiteSpace(intent.Brand))
            {
                return await BuildBrandInventoryReplyAsync(conversationId);
            }

            var category = intent.Category;

            var result = await _toolClient.GetProductsByFiltersAsync(
                brand,
                null,
                null,
                category,
                take: 1);

            var count = ResolveCount(result);
            var filterText = BuildCountFilterText(brand, category);

            var reply = count == 0
                ? $"Hiện shop chưa có xe nào theo nhóm {filterText} trong hệ thống."
                : $"Hiện shop có {count} xe theo nhóm {filterText} trong hệ thống.";

            return new ChatResponse
            {
                Success = true,
                ConversationId = conversationId,
                UsedAI = false,
                UsedTool = ToolNames.GetProductsByFilters,
                Reply = reply,
                Products = new List<ChatProductCard>()
            };
        }

        private async Task<ChatResponse> BuildBrandInventoryReplyAsync(string conversationId)
        {
            var countTasks = KnownBrands
                .Select(async brand =>
                {
                    var result = await _toolClient.GetProductsByFiltersAsync(
                        brand,
                        null,
                        null,
                        null,
                        take: 200);

                    return new
                    {
                        Brand = brand,
                        Count = ResolveCount(result)
                    };
                })
                .ToArray();

            var brandCounts = (await Task.WhenAll(countTasks))
                .Where(x => x.Count > 0)
                .OrderBy(x => x.Brand)
                .ToList();

            var brands = brandCounts.Select(x => x.Brand).ToList();
            var brandList = brands.Count == 0
                ? "chưa có hãng nào"
                : string.Join(", ", brands);

            var detail = brandCounts.Count == 0
                ? string.Empty
                : $" ({string.Join("; ", brandCounts.Select(x => $"{x.Brand}: {x.Count} xe"))})";

            return new ChatResponse
            {
                Success = true,
                ConversationId = conversationId,
                UsedAI = false,
                UsedTool = ToolNames.GetProductsByFilters,
                Reply = $"Hiện shop có {brandCounts.Count} hãng xe: {brandList}{detail}.",
                Products = new List<ChatProductCard>()
            };
        }

        private static bool AsksBrandInventory(string normalizedText)
        {
            return ContainsAny(normalizedText,
    "bao nhieu hang",
    "may hang",
    "co cac hang nao",
    "co nhung hang nao",
    "cac hang xe",
    "nhung hang xe",
    "shop ban hang nao",
    "ben minh ban hang nao",
    "cua hang co hang nao",
    "danh sach hang");
        }

        private static bool LooksLikeWholeShopCount(string normalizedText)
        {
            return ContainsAny(normalizedText,
                "shop",
                "cua hang",
                "ben minh",
                "ben shop",
                "toan bo",
                "tat ca");
        }

        private static bool ContainsAny(string text, params string[] values)
        {
            if (string.IsNullOrWhiteSpace(text) || values == null || values.Length == 0)
                return false;

            return values.Any(x =>
                !string.IsNullOrWhiteSpace(x) &&
                text.Contains(x, StringComparison.OrdinalIgnoreCase));
        }

        private static int ResolveCount(ProductSearchResponseDto? result)
        {
            if (result == null)
                return 0;

            if (result.Items != null && result.Items.Count > 0)
                return result.Items.Count;

            return result.Count;
        }
        private static string BuildCountFilterText(string? brand, string? category)
        {
            var parts = new List<string>();

            if (!string.IsNullOrWhiteSpace(brand))
                parts.Add($"hãng {brand.Trim()}");

            if (!string.IsNullOrWhiteSpace(category))
                parts.Add(DisplayCategory(category));

            return parts.Count == 0
                ? "toàn bộ xe"
                : string.Join(" ", parts);
        }

        private static string DisplayCategory(string category)
        {
            var normalized = NormalizeCategory(category);

            return normalized switch
            {
                "xe ga" => "xe ga",
                "xe so" => "xe số",
                "con tay" => "côn tay",
                _ => category.Trim()
            };
        }
        private static List<ProductSummaryDto> PickBrandHighlights(
    IEnumerable<ProductSummaryDto> products,
    string brand,
    int take)
        {
            var items = products
                .Where(x => x != null)
                .Where(x => !string.IsNullOrWhiteSpace(x.Ten))
                .ToList();

            string[] preferredNames = NormalizeText(brand) switch
            {
                "honda" => new[]
                {
            "Honda Vision",
            "Honda Air Blade",
            "Honda Future",
            "Honda Winner X",
            "Honda PCX",
            "Honda SH 150i",
            "Honda Wave"
        },
                "yamaha" => new[]
                {
            "Yamaha Janus",
            "Yamaha Latte",
            "Yamaha Grande",
            "Yamaha Freego",
            "Yamaha Sirius",
            "Yamaha Jupiter",
            "Yamaha Exciter"
        },
                "suzuki" => new[]
                {
            "Suzuki Address 110",
            "Suzuki Impulse 125",
            "Suzuki Burgman 125",
            "Suzuki GD110",
            "Suzuki Raider R150",
            "Suzuki Smash 110"
        },
                "sym" => new[]
                {
            "SYM Attila Venus",
            "SYM Shark Mini",
            "SYM Galaxy Sport",
            "SYM Elegant 110",
            "SYM Passing 50",
            "SYM Angela 50"
        },
                "piaggio" => new[]
                {
            "Piaggio Liberty 125",
            "Piaggio Medley",
            "Piaggio Vespa LX",
            "Piaggio Zip 100",
            "Piaggio Vespa Primavera"
        },
                _ => Array.Empty<string>()
            };

            var selected = new List<ProductSummaryDto>();

            foreach (var name in preferredNames)
            {
                var match = items.FirstOrDefault(x =>
                    string.Equals(x.Ten, name, StringComparison.OrdinalIgnoreCase));

                if (match != null && selected.All(x => x.Id != match.Id))
                    selected.Add(match);

                if (selected.Count >= take)
                    return selected;
            }

            foreach (var item in items.OrderByDescending(x => x.SoLuong).ThenByDescending(x => x.Gia))
            {
                if (selected.All(x => x.Id != item.Id))
                    selected.Add(item);

                if (selected.Count >= take)
                    break;
            }

            return selected;
        }
        private static List<ProductSummaryDto> PickCategoryHighlights(
       IEnumerable<ProductSummaryDto> products,
       string category,
       int take)
        {
            var normalizedCategory = NormalizeCategory(category);

            var items = products
                .Where(x => x != null)
                .Where(x => !string.IsNullOrWhiteSpace(x.Ten))
                .Where(x => NormalizeCategory(x.Loai) == normalizedCategory)
                .ToList();

            var selected = PickDiversePriceRange(items, take);

            if (selected.Count > 0)
                return selected;

            return items
                .OrderByDescending(x => x.SoLuong)
                .ThenByDescending(x => x.Gia)
                .Take(take)
                .ToList();
        }
        private static List<ProductSummaryDto> PickDiversePriceRange(
    List<ProductSummaryDto> items,
    int take)
        {
            var validItems = items
                .Where(x => x.Gia > 0)
                .OrderBy(x => x.Gia)
                .ToList();

            if (validItems.Count <= take)
                return validItems;

            var selected = new List<ProductSummaryDto>();

            int[] indexes =
            {
        0,
        validItems.Count / 4,
        validItems.Count / 2,
        validItems.Count * 3 / 4,
        validItems.Count - 1
    };

            foreach (var index in indexes)
            {
                var item = validItems[index];

                if (selected.All(x => x.Id != item.Id))
                    selected.Add(item);

                if (selected.Count >= take)
                    break;
            }

            foreach (var item in validItems.OrderByDescending(x => x.SoLuong))
            {
                if (selected.All(x => x.Id != item.Id))
                    selected.Add(item);

                if (selected.Count >= take)
                    break;
            }

            return selected.Take(take).ToList();
        }
        private async Task<ChatResponse> HandleHighStockQuestionAsync(
    string conversationId,
    ParsedIntent intent)
        {
            var result = await _toolClient.GetProductsByFiltersAsync(
                brand: null,
                minPrice: null,
                maxPrice: null,
                category: null,
                take: 200);

            var items = result?.Items?
                .Where(x => x != null && x.SoLuong > 0)
                .OrderByDescending(x => x.SoLuong)
                .ThenBy(x => x.Gia)
                .Take(5)
                .ToList() ?? new List<ProductSummaryDto>();

            if (items.Count == 0)
            {
                return new ChatResponse
                {
                    Success = true,
                    ConversationId = conversationId,
                    UsedAI = false,
                    UsedTool = ToolNames.GetProductsByFilters,
                    Reply = "Hiện mình chưa lấy được dữ liệu tồn kho trong hệ thống.",
                    Products = new List<ChatProductCard>()
                };
            }

            await SaveSearchContextAsync(conversationId, items, intent);

            return new ChatResponse
            {
                Success = true,
                ConversationId = conversationId,
                UsedAI = false,
                UsedTool = ToolNames.GetProductsByFilters,
                Reply = "Các mẫu hiện còn nhiều hàng nhất trong shop là:",
                Products = items.Select(MapToCard).ToList()
            };
        }

        private static bool LooksLikeHighStockQuestion(string message)
        {
            var text = NormalizeText(message);

            return ContainsAny(text,
                "xe nao con nhieu hang",
                "mau nao con nhieu hang",
                "con nao con nhieu hang",
                "xe con nhieu hang",
                "mau con nhieu hang",
                "con nhieu hang",
                "nhieu hang",
                "ton kho nhieu",
                "hang nhieu",
                "so luong nhieu",
                "xe nao con nhieu",
                "mau nao con nhieu");
        }
    }
}
