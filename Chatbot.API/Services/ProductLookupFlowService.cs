using System.Text;
using System.Text.RegularExpressions;
using Chatbot.API.Helpers;
using Chatbot.API.Models.Intent;
using Chatbot.API.Models.Responses;
using Chatbot.API.Models.ToolApi;
using Chatbot.API.Services.Conversation;
using Chatbot.API.Services.Interfaces;
using Chatbot.API.Tools;

namespace Chatbot.API.Services
{
    public class ProductLookupFlowService : IProductLookupFlowService
    {
        private readonly IWebBanXeMayToolClient _toolClient;
        private readonly IConversationPreferenceService _conversationPreferenceService;
        private readonly ILogger<ProductLookupFlowService> _logger;

        private static readonly Dictionary<string, string> ProductAliasMap =
            new(StringComparer.OrdinalIgnoreCase)
            {
                ["ab"] = "Honda Air Blade",
                ["air blade"] = "Honda Air Blade",
                ["vision"] = "Honda Vision",
                ["future"] = "Honda Future",
                ["winner"] = "Honda Winner X",
                ["winner x"] = "Honda Winner X",
                ["sh"] = "Honda SH 150i",
                ["sh 150"] = "Honda SH 150i",
                ["sh150"] = "Honda SH 150i",
                ["sh 150i"] = "Honda SH 150i",
                ["sh150i"] = "Honda SH 150i",
                ["honda sh"] = "Honda SH 150i",
                ["honda sh 150i"] = "Honda SH 150i",
                ["wave"] = "Honda Wave",
                ["janus"] = "Yamaha Janus",
                ["latte"] = "Yamaha Latte",
                ["grande"] = "Yamaha Grande",
                ["exciter"] = "Yamaha Exciter",
                ["jupiter"] = "Yamaha Jupiter",
                ["freego"] = "Yamaha Freego",
                ["zip"] = "Piaggio Zip 100",
                ["zip 100"] = "Piaggio Zip 100",
                ["medley"] = "Piaggio Medley",
                ["liberty"] = "Piaggio Liberty",
                ["impulse"] = "Suzuki Impulse 125",
                ["impulse 125"] = "Suzuki Impulse 125",
                ["address"] = "Suzuki Address 110",
                ["address 110"] = "Suzuki Address 110",
                ["burgman"] = "Suzuki Burgman 125",
                ["gd110"] = "Suzuki GD110",
                ["gd 110"] = "Suzuki GD110",
                ["husky"] = "SYM Husky",
                ["attila"] = "SYM Attila Venus",
                ["attila venus"] = "SYM Attila Venus",
                ["galaxy"] = "SYM Galaxy Sport",
                ["galaxy sport"] = "SYM Galaxy Sport",
                ["visison"] = "Honda Vision",
                ["visson"] = "Honda Vision",
                ["visoin"] = "Honda Vision",

                ["airbalde"] = "Honda Air Blade",
                ["air balde"] = "Honda Air Blade",
                ["air blad"] = "Honda Air Blade",
                ["air blae"] = "Honda Air Blade",
                ["airb lade"] = "Honda Air Blade"
            };

        public ProductLookupFlowService(
            IWebBanXeMayToolClient toolClient,
            IConversationPreferenceService conversationPreferenceService,
            ILogger<ProductLookupFlowService> logger)
        {
            _toolClient = toolClient;
            _conversationPreferenceService = conversationPreferenceService;
            _logger = logger;
        }

        public async Task<ChatResponse?> HandleAsync(
            string conversationId,
            string normalizedMessage,
            ParsedIntent intent,
            CustomerPreferenceProfile profile)
        {
            var safeLookupMessage = NormalizeText(normalizedMessage)
      .Replace("?", " ")
      .Replace("  ", " ")
      .Trim();

            var effectiveLookupField = !string.IsNullOrWhiteSpace(intent.LookupField)
                ? intent.LookupField
                : InferLookupField(safeLookupMessage);
            if (string.Equals(effectiveLookupField, "detail", StringComparison.OrdinalIgnoreCase) &&
                LooksLikeCategoryQuestion(safeLookupMessage))
            {
                effectiveLookupField = "category";
            }
            _logger.LogWarning(
    "LOOKUP FIELD DEBUG => Raw={Raw}, Safe={Safe}, IntentField={IntentField}, EffectiveField={EffectiveField}",
    normalizedMessage,
    safeLookupMessage,
    intent.LookupField,
    effectiveLookupField);
            bool hasLookupField = !string.IsNullOrWhiteSpace(effectiveLookupField);
            bool hasStrongLookupContext =
     !string.IsNullOrWhiteSpace(profile.LastLookupProductName) ||
     !string.IsNullOrWhiteSpace(profile.LastResolvedProductName);

            bool hasVisibleListContext =
                profile.LastMentionedProducts?.Any() == true ||
                profile.LastSearchProductNames?.Any() == true ||
                profile.LastRecommendedProducts?.Any() == true ||
                profile.CurrentRecommendedProducts?.Any() == true;

            bool hasLookupContext = hasStrongLookupContext || hasVisibleListContext;
            bool isReferenceLookupFollowUp = IsLookupReferenceLikeMessage(normalizedMessage);
            bool hasExplicitProductSignal = HasExplicitProductSignal(normalizedMessage, intent);
            var unknownLookupCandidate = ExtractLookupCandidateFromMessage(normalizedMessage);

            if (isReferenceLookupFollowUp && !hasLookupContext)
            {
                return new ChatResponse
                {
                    Success = true,
                    ConversationId = conversationId,
                    UsedAI = false,
                    Reply = "Bạn đang hỏi mẫu xe nào vậy? Bạn cho mình tên xe cụ thể như Honda Vision, Yamaha Latte hoặc Air Blade để mình tư vấn chính xác nhé."
                };
            }

            bool looksLikeSpecificUnknownModel =
                !string.IsNullOrWhiteSpace(unknownLookupCandidate) &&
                unknownLookupCandidate.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length >= 2;
            bool isContextualLookupFollowUp =
     hasLookupContext &&
     (
         LookupConversationRules.LooksLikeLookupFollowUp(normalizedMessage) ||
         LooksLikeLookupFieldQuestion(normalizedMessage) ||
         LooksLikeCriterionFollowUp(normalizedMessage)
     );

            bool isPriceLookup = string.Equals(effectiveLookupField, "price", StringComparison.OrdinalIgnoreCase);
            bool isStockLookup = string.Equals(effectiveLookupField, "stock", StringComparison.OrdinalIgnoreCase);

            if (looksLikeSpecificUnknownModel &&
                !hasLookupContext &&
                !LooksLikeCriterionFollowUp(normalizedMessage) &&
                !LooksLikeCategoryQuestion(normalizedMessage) &&
                (intent.MentionedProducts == null || intent.MentionedProducts.All(string.IsNullOrWhiteSpace)))
            {
                return new ChatResponse
                {
                    Success = true,
                    ConversationId = conversationId,
                    UsedAI = false,
                    UsedTool = ToolNames.SearchProducts,
                    Reply = await BuildLookupNotFoundReplyAsync(intent, profile, normalizedMessage),
                    Products = new List<ChatProductCard>()
                };
            }

            // 2. Nếu hỏi tồn kho mà không nói rõ xe:
            // - có context lookup gần nhất thì cho phép follow-up
            // - không có context thì hỏi lại
            if (hasLookupField &&
                isStockLookup &&
                !hasExplicitProductSignal &&
                !isReferenceLookupFollowUp &&
                !hasLookupContext)
            {
                return new ChatResponse
                {
                    Success = true,
                    ConversationId = conversationId,
                    UsedAI = false,
                    Reply = "Bạn muốn mình kiểm tra tồn kho của mẫu xe nào vậy? Bạn nhập rõ tên xe giúp mình nhé, ví dụ: Honda Vision, Air Blade hoặc SH 150i."
                };
            }

            // 3. Các lookup khác mà không rõ xe thì hỏi lại
            if (hasLookupField &&
    !isPriceLookup &&
    !isStockLookup &&
    !hasExplicitProductSignal &&
    !looksLikeSpecificUnknownModel &&
    !isReferenceLookupFollowUp &&
    !isContextualLookupFollowUp)
            {
                return new ChatResponse
                {
                    Success = true,
                    ConversationId = conversationId,
                    UsedAI = false,
                    Reply = "Bạn muốn mình tra thông tin của mẫu xe nào vậy? Bạn nhập rõ tên xe giúp mình nhé, ví dụ: Honda Vision, Air Blade hoặc SH 150i."
                };
            }
            bool hasCurrentTurnProduct =
    intent.MentionedProducts != null &&
    intent.MentionedProducts.Any(x => !string.IsNullOrWhiteSpace(x));

            bool hasExplicitNewProductInCurrentTurn =
                hasCurrentTurnProduct ||
                !string.IsNullOrWhiteSpace(DetectProductNameFromText(normalizedMessage));
            bool isLookupFollowUp =
        hasLookupContext &&
        !hasExplicitNewProductInCurrentTurn &&
        !hasExplicitProductSignal &&
        (
            isReferenceLookupFollowUp ||
            isContextualLookupFollowUp ||
            LooksLikeLookupFieldQuestion(normalizedMessage) ||
            (
                string.Equals(profile.ActiveFlow, ChatFlowType.ProductLookup, StringComparison.OrdinalIgnoreCase) &&
                hasLookupField
            )
        );

            bool routeAlreadyLookup =
                string.Equals(profile.ActiveFlow, ChatFlowType.ProductLookup, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(intent.RouteFlow, ChatFlowType.ProductLookup, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(intent.IntentType, "product_lookup", StringComparison.OrdinalIgnoreCase);

            bool hasOnlyProductName =
     !string.IsNullOrWhiteSpace(DetectProductNameFromText(normalizedMessage)) &&
     string.IsNullOrWhiteSpace(intent.LookupField);

            if (!routeAlreadyLookup &&
                !intent.IsDirectProductLookup &&
                !isLookupFollowUp &&
                !hasOnlyProductName)
            {
                return null;
            }

            var hasSearchableCandidate =
     intent.MentionedProducts != null && intent.MentionedProducts.Count > 0;

          if (!hasSearchableCandidate &&
    !hasLookupContext &&
    !intent.IsDirectProductLookup &&
    !hasExplicitProductSignal &&
    !looksLikeSpecificUnknownModel)
{
    return null;
}

            ProductSummaryDto? resolvedProduct = null;

            var candidateNames = BuildCandidateNames(intent, profile, normalizedMessage);
            if (CurrentMessageHasExtraNumberForMentionedProduct(normalizedMessage, intent) &&
     !LooksLikeOrdinalReference(normalizedMessage))
            {
                return new ChatResponse
                {
                    Success = true,
                    ConversationId = conversationId,
                    UsedAI = false,
                    UsedTool = ToolNames.SearchProducts,
                    Reply = await BuildLookupNotFoundReplyAsync(intent, profile, normalizedMessage)
                };
            }
            if (looksLikeSpecificUnknownModel &&
                !LooksLikeCriterionFollowUp(normalizedMessage) &&
                !LooksLikeCategoryQuestion(normalizedMessage) &&
                (intent.MentionedProducts == null || intent.MentionedProducts.All(string.IsNullOrWhiteSpace)))
            {
                var explicitCandidate = ExtractLookupCandidateFromMessage(normalizedMessage);
                ProductSummaryDto? explicitMatch = null;

                if (!string.IsNullOrWhiteSpace(explicitCandidate))
                {
                    explicitMatch = await SearchBestProductByNameAsync(explicitCandidate);
                }

                if (explicitMatch == null)
                {
                    return new ChatResponse
                    {
                        Success = true,
                        ConversationId = conversationId,
                        UsedAI = false,
                        UsedTool = ToolNames.SearchProducts,
                        Reply = await BuildLookupNotFoundReplyAsync(intent, profile, normalizedMessage),
                        Products = new List<ChatProductCard>()
                    };
                }

                resolvedProduct = explicitMatch;
            }
           
            else if (isLookupFollowUp && hasLookupContext)
            {
                if (hasStrongLookupContext)
                {
                    resolvedProduct = await ResolveFromLookupContextAsync(profile, normalizedMessage);
                }
                else if (hasVisibleListContext && isReferenceLookupFollowUp)
                {
                    resolvedProduct = await ResolveFromLookupContextAsync(profile, normalizedMessage);
                }
            }
            else if (isReferenceLookupFollowUp && candidateNames.Count > 0)
            {
                foreach (var candidate in candidateNames)
                {
                    resolvedProduct = await SearchBestProductByNameAsync(candidate);
                    if (resolvedProduct != null)
                        break;
                }
            }
            _logger.LogWarning(
     "LOOKUP CANDIDATES => Message={Message}, Candidates={Candidates}, IntentMentioned={Mentioned}, LastLookup={LastLookup}, LastResolved={LastResolved}",
     normalizedMessage,
     string.Join(" | ", candidateNames),
     string.Join(" | ", intent.MentionedProducts ?? new List<string>()),
     profile.LastLookupProductName,
     profile.LastResolvedProductName);

            if (resolvedProduct == null && hasExplicitNewProductInCurrentTurn)
            {
                resolvedProduct = await ResolveCurrentTurnProductOnlyAsync(intent, normalizedMessage);

                if (resolvedProduct == null)
                {
                    var freshProductName =
                        intent.MentionedProducts?
                            .FirstOrDefault(x => !string.IsNullOrWhiteSpace(x))
                        ?? DetectProductNameFromText(normalizedMessage)
                        ?? ExtractLookupCandidateFromMessage(normalizedMessage)
                        ?? "mẫu xe này";

                    return new ChatResponse
                    {
                        Success = true,
                        ConversationId = conversationId,
                        UsedAI = false,
                        UsedTool = ToolNames.SearchProducts,
                        Reply = $"Hiện shop chưa tìm thấy mẫu **{freshProductName}** trong dữ liệu sản phẩm. " +
                                "Bạn kiểm tra lại tên xe giúp mình, hoặc có thể hỏi mẫu khác như Honda Vision, Air Blade, Yamaha Grande nhé.",
                        Products = new List<ChatProductCard>()
                    };
                }
            }
            else
            {
                resolvedProduct ??= await ResolveBestProductAsync(intent, profile, normalizedMessage);
            }
            if (resolvedProduct == null && isReferenceLookupFollowUp && hasStrongLookupContext)
            {
                resolvedProduct = await ResolveFromLookupContextAsync(profile, normalizedMessage);
            }

            if (resolvedProduct == null)
            {
                var fallbackReply = await BuildLookupNotFoundReplyAsync(
                    intent,
                    profile,
                    normalizedMessage);

                return new ChatResponse
                {
                    Success = true,
                    ConversationId = conversationId,
                    UsedAI = false,
                    UsedTool = ToolNames.SearchProducts,
                    Reply = fallbackReply
                };
            }
            var lookupContextNames =
                candidateNames != null && candidateNames.Count > 0
                    ? candidateNames
                    : new List<string> { resolvedProduct.Ten };

            await SaveLookupContextAsync(conversationId, resolvedProduct, lookupContextNames);
            _logger.LogWarning(
    "LOOKUP CONTEXT SAVED => {ProductName}",
    resolvedProduct.Ten);
            var lookupIntent = intent.Clone();
            lookupIntent.LookupField = effectiveLookupField;

            var reply = await BuildLookupReplyAsync(resolvedProduct, lookupIntent, normalizedMessage);

            bool shouldAttachCard =
    string.IsNullOrWhiteSpace(effectiveLookupField) ||
    effectiveLookupField == "detail" ||
    effectiveLookupField == "price" ||
    effectiveLookupField == "stock" ||
    effectiveLookupField == "category";

            return new ChatResponse
            {
                Success = true,
                ConversationId = conversationId,
                UsedAI = false,
                UsedTool = ToolNames.SearchProducts,
                Reply = reply,
                Products = shouldAttachCard
                    ? new List<ChatProductCard>
                    {
            MapToCard(resolvedProduct)
                    }
                    : new List<ChatProductCard>()
            };
        }

        private async Task<ProductSummaryDto?> ResolveBestProductAsync(
     ParsedIntent intent,
     CustomerPreferenceProfile profile,
     string normalizedMessage)
        {
            var candidateNames = BuildCandidateNames(intent, profile, normalizedMessage);

            foreach (var candidate in candidateNames)
            {
                var bestMatch = await SearchBestProductByNameAsync(candidate);
                if (bestMatch != null)
                    return bestMatch;
            }

            return null;
        }
        private async Task<ProductSummaryDto?> ResolveCurrentTurnProductOnlyAsync(
    ParsedIntent intent,
    string normalizedMessage)
        {
            var candidates = new List<string>();

            if (intent.MentionedProducts != null)
            {
                candidates.AddRange(intent.MentionedProducts
                    .Where(x => !string.IsNullOrWhiteSpace(x)));
            }

            var detectedName = DetectProductNameFromText(normalizedMessage);
            if (!string.IsNullOrWhiteSpace(detectedName))
            {
                candidates.Add(detectedName);
            }

            var explicitCandidate = ExtractLookupCandidateFromMessage(normalizedMessage);
            if (!string.IsNullOrWhiteSpace(explicitCandidate))
            {
                candidates.Add(explicitCandidate);
            }

            foreach (var candidate in candidates
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var bestMatch = await SearchBestProductByNameAsync(candidate);
                if (bestMatch != null)
                    return bestMatch;
            }

            return null;
        }
        private Task<string> BuildLookupNotFoundReplyAsync(
    ParsedIntent intent,
    CustomerPreferenceProfile profile,
    string normalizedMessage)
        {
            var productHint = DetectProductModelHint(normalizedMessage);

            if (!string.IsNullOrWhiteSpace(productHint))
            {
                return Task.FromResult(
                    $"Hiện shop chưa tìm thấy mẫu **{productHint}** trong dữ liệu sản phẩm. " +
                    "Bạn kiểm tra lại tên xe giúp mình, hoặc có thể hỏi theo hãng như: Honda có xe nào, Yamaha có xe nào nhé.");
            }

            return Task.FromResult(
                "Mình chưa tìm thấy đúng mẫu xe bạn đang hỏi trong dữ liệu hiện tại. " +
                "Bạn nhập lại tên xe rõ hơn giúp mình nhé, ví dụ: Honda Vision, Air Blade, Yamaha Grande.");
        }
        private async Task<List<ProductSummaryDto>> FindFallbackProductsAsync(
            ParsedIntent intent,
            CustomerPreferenceProfile profile,
            string normalizedMessage)
        {
            var brand = intent.Brand ?? profile.PreferredBrand;
            var category = intent.Category ?? profile.PreferredCategory;

            // Ưu tiên: nếu user có nói hãng hoặc category thì tìm theo bộ lọc trước
            if (!string.IsNullOrWhiteSpace(brand) || !string.IsNullOrWhiteSpace(category))
            {
                var filtered = await _toolClient.GetProductsByFiltersAsync(
                    brand: string.IsNullOrWhiteSpace(brand) ? null : brand,
                    minPrice: intent.PriceMin ?? profile.PriceMin,
                    maxPrice: intent.PriceMax ?? profile.PriceMax,
                    category: string.IsNullOrWhiteSpace(category) ? null : category,
                    take: 6);

                var filteredItems = filtered?.Items?
                    .Where(x => x != null)
                    .OrderByDescending(x => x.SoLuong)
                    .ToList() ?? new List<ProductSummaryDto>();

                if (filteredItems.Count > 0)
                    return filteredItems;
            }

            // Fallback: lấy từ các candidate còn dùng được
            var candidateNames = BuildCandidateNames(intent, profile, normalizedMessage);

            foreach (var candidate in candidateNames)
            {
                var core = RemoveKnownBrandPrefix(candidate);
                var query = !string.IsNullOrWhiteSpace(core) ? core : candidate;

                var searchResult = await _toolClient.SearchProductsAsync(query, 6);
                var items = searchResult?.Items?
                    .Where(x => x != null)
                    .OrderByDescending(x => x.SoLuong)
                    .ToList();

                if (items != null && items.Count > 0)
                    return items;
            }

            return new List<ProductSummaryDto>();
        }
        private static List<string> BuildCandidateNames(
      ParsedIntent intent,
      CustomerPreferenceProfile profile,
      string normalizedMessage)
        {
            var candidates = new List<string>();

            if (intent.MentionedProducts != null && intent.MentionedProducts.Count > 0)
                candidates.AddRange(intent.MentionedProducts);

            if (!string.IsNullOrWhiteSpace(profile.LastLookupProductName))
                candidates.Add(profile.LastLookupProductName);

            if (!string.IsNullOrWhiteSpace(profile.LastResolvedProductName))
                candidates.Add(profile.LastResolvedProductName);

            if (profile.LastLookupCandidateNames != null && profile.LastLookupCandidateNames.Count > 0)
                candidates.AddRange(profile.LastLookupCandidateNames);

            if (profile.LastMentionedProducts != null && profile.LastMentionedProducts.Count > 0)
                candidates.AddRange(profile.LastMentionedProducts);

            if (profile.LastSearchProductNames != null && profile.LastSearchProductNames.Count > 0)
                candidates.AddRange(profile.LastSearchProductNames);

            if (profile.LastRecommendedProducts != null && profile.LastRecommendedProducts.Count > 0)
                candidates.AddRange(profile.LastRecommendedProducts);

            if (profile.CurrentRecommendedProducts != null && profile.CurrentRecommendedProducts.Count > 0)
                candidates.AddRange(profile.CurrentRecommendedProducts);
            var unknownCandidate = ExtractLookupCandidateFromMessage(normalizedMessage);
            if (!string.IsNullOrWhiteSpace(unknownCandidate))
                candidates.Add(unknownCandidate);
            return candidates
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        private static string? ExtractLookupCandidateFromMessage(string? message)
        {
            var originalText = NormalizeText(message);
            if (LooksLikeLookupFieldQuestion(originalText) ||
    LooksLikePureLookupFollowUp(originalText))
            {
                return null;
            }
            if (IsLookupReferenceLikeMessage(originalText) && LooksLikeCriterionFollowUp(originalText))
                return null;

            var text = CleanLookupCandidateText(message);

            if (string.IsNullOrWhiteSpace(text))
                return null;
            if (IsLookupReferenceLikeMessage(text) && LooksLikeCriterionFollowUp(text))
                return null;
            if (LooksLikeOrdinalReference(text))
                return null;
            if (IsGenericLookupWord(text))
                return null;

            return text;
        }
        private static bool LooksLikeOrdinalReference(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return false;

            text = NormalizeText(text);

            return text.Contains("thu 1") ||
                   text.Contains("thu nhat") ||
                   text.Contains("thu 2") ||
                   text.Contains("thu hai") ||
                   text.Contains("thu 3") ||
                   text.Contains("thu ba") ||
                   text.Contains("dau tien") ||
                   text.Contains("xe dau") ||
                   text.Contains("mau dau") ||
                   text.Contains("xe cuoi") ||
                   text.Contains("mau cuoi") ||
                   text.Contains("cuoi cung");
        }
        private static string CleanLookupCandidateText(string? message)
        {
            if (string.IsNullOrWhiteSpace(message))
                return string.Empty;

            var text = NormalizeText(message);

            text = Regex.Replace(
                text,
                @"\bco\s+phai\s+(?:la\s+)?(?:xe\s+)?(?:tay\s+ga|xe\s+ga|xe\s+so|con\s+tay)\s+khong\b",
                " ",
                RegexOptions.IgnoreCase);

            text = Regex.Replace(
                text,
                @"\b(?:con\s+hang|con|co)\s+(?:khong|ko|k)\b\s*$",
                " ",
                RegexOptions.IgnoreCase);

            text = Regex.Replace(
                text,
                @"\b(?:gia|bao\s+nhieu|co\s+khong|con\s+khong)\b\s*$",
                " ",
                RegexOptions.IgnoreCase);

            text = Regex.Replace(
                text,
                @"\b(cho\s+xem|xem\s+thu|xem\s+giup|xem|mo\s+ta\s+xe|mo\s+ta|mo\s+tu\s+xe|mo\s+tu|m\s+tu\s+xe|m\s+tu|thong\s+tin\s+xe|thong\s+tin|chi\s+tiet\s+xe|chi\s+tiet|review\s+xe|review|gia|bao\s+nhieu|con\s+hang|ton\s+kho|co\s+khong|con\s+khong|xe|mau|con)\b",
                " ",
                RegexOptions.IgnoreCase);

            return Regex.Replace(text, @"\s+", " ").Trim();
        }
        private static string? DetectProductModelHint(string? message)
        {
            var text = CleanLookupCandidateText(message);

            if (string.IsNullOrWhiteSpace(text))
                return null;

            if (IsGenericLookupWord(text))
                return null;

            return text;
        }
        private static string? DetectProductNameFromText(string? message)
        {
            if (string.IsNullOrWhiteSpace(message))
                return null;

            var text = NormalizeText(message);

            foreach (var alias in ProductAliasMap.OrderByDescending(x => x.Key.Length))
            {
                if (ContainsWholePhrase(text, NormalizeText(alias.Key)))
                    return alias.Value;
            }

            return null;
        }
        private static bool ContainsWholePhrase(string text, string phrase)
        {
            if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(phrase))
                return false;

            return System.Text.RegularExpressions.Regex.IsMatch(
                text,
                $@"(?<!\p{{L}}|\p{{N}}){System.Text.RegularExpressions.Regex.Escape(phrase)}(?!\p{{L}}|\p{{N}})",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        }
        private static List<string> BuildSearchQueries(string candidate)
        {
            var queries = new List<string>();
            var normalized = NormalizeText(candidate);

            if (!string.IsNullOrWhiteSpace(candidate))
                queries.Add(candidate.Trim());

            if (ProductAliasMap.TryGetValue(normalized, out var mapped) && !string.IsNullOrWhiteSpace(mapped))
                queries.Add(mapped);

            var coreName = RemoveKnownBrandPrefix(candidate);
            if (!string.IsNullOrWhiteSpace(coreName) &&
                !queries.Any(x => string.Equals(x, coreName, StringComparison.OrdinalIgnoreCase)))
            {
                queries.Add(coreName);
            }

            if (ProductAliasMap.TryGetValue(NormalizeText(coreName), out var mappedFromCore) &&
                !queries.Any(x => string.Equals(x, mappedFromCore, StringComparison.OrdinalIgnoreCase)))
            {
                queries.Add(mappedFromCore);
            }

            return queries
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        private static bool IsLookupReferenceLikeMessage(string message)
        {
            if (string.IsNullOrWhiteSpace(message))
                return false;

            var text = NormalizeText(message);

            return text.Contains("mau nay") ||
                   text.Contains("con nay") ||
                   text.Contains("xe nay") ||
                   text.Contains("mau do") ||
                   text.Contains("con do") ||
                   text.Contains("xe do") ||
                   text.Contains("mau kia") ||

                text.Contains("mẫu đó") ||
                   text.Contains("mau do") ||
                   text.Contains("mẫu này") ||
                   text.Contains("mau nay") ||
                   text.Contains("mẫu trên") ||
                   text.Contains("mau tren") ||
                   text.Contains("con đó") ||
                   text.Contains("con do") ||
                   text.Contains("con này") ||
                   text.Contains("con nay") ||
                   text.Contains("xe đó") ||
                   text.Contains("xe do") ||
                   text.Contains("xe này") ||
                   text.Contains("xe nay") ||
                   text.Contains("xe trên") ||
                   text.Contains("xe tren") ||
                   text.Contains("mẫu kia") ||
                   text.Contains("con kia") ||
                   text.Contains("xe kia") ||
                   text.Contains("dau tien") ||
                   text.Contains("thu 2") ||
                   text.Contains("thu hai");
        }
        private async Task<ProductSummaryDto?> ResolveFromLookupContextAsync(
    CustomerPreferenceProfile profile,
    string normalizedMessage)
        {
            var text = NormalizeText(normalizedMessage);
            int index = ExtractReferencedIndexSafe(normalizedMessage);
            if (index >= 0)
            {
                var ordinalSources = new List<List<string>>();

                if (profile.LastRecommendedProducts != null && profile.LastRecommendedProducts.Count > 0)
                    ordinalSources.Add(profile.LastRecommendedProducts);

                if (profile.CurrentRecommendedProducts != null && profile.CurrentRecommendedProducts.Count > 0)
                    ordinalSources.Add(profile.CurrentRecommendedProducts);

                if (profile.BaseRecommendedProducts != null && profile.BaseRecommendedProducts.Count > 0)
                    ordinalSources.Add(profile.BaseRecommendedProducts);

                if (profile.LastMentionedProducts != null && profile.LastMentionedProducts.Count > 0)
                    ordinalSources.Add(profile.LastMentionedProducts);

                if (profile.LastLookupCandidateNames != null && profile.LastLookupCandidateNames.Count > 0)
                    ordinalSources.Add(profile.LastLookupCandidateNames);

                foreach (var source in ordinalSources)
                {
                    var cleanSource = source
                        .Where(x => !string.IsNullOrWhiteSpace(x))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();

                    if (cleanSource.Count == 0)
                        continue;

                    string? selectedOrdinalName = null;

                    if (index == int.MaxValue)
                    {
                        selectedOrdinalName = cleanSource.Last();
                    }
                    else if (index < cleanSource.Count)
                    {
                        selectedOrdinalName = cleanSource[index];
                    }

                    if (!string.IsNullOrWhiteSpace(selectedOrdinalName))
                    {
                        var product = await SearchBestProductByNameAsync(selectedOrdinalName);
                        if (product != null)
                            return product;
                    }
                }
            }
            var listCandidates = new List<string>();

            if (profile.LastLookupCandidateNames != null)
            {
                listCandidates.AddRange(profile.LastLookupCandidateNames
                    .Where(x => !string.IsNullOrWhiteSpace(x)));
            }

            if (profile.LastMentionedProducts != null)
            {
                listCandidates.AddRange(profile.LastMentionedProducts
                    .Where(x => !string.IsNullOrWhiteSpace(x)));
            }

            if (profile.LastSearchProductNames != null)
            {
                listCandidates.AddRange(profile.LastSearchProductNames
                    .Where(x => !string.IsNullOrWhiteSpace(x)));
            }

            if (profile.LastRecommendedProducts != null)
            {
                listCandidates.AddRange(profile.LastRecommendedProducts
                    .Where(x => !string.IsNullOrWhiteSpace(x)));
            }

            if (profile.CurrentRecommendedProducts != null)
            {
                listCandidates.AddRange(profile.CurrentRecommendedProducts
                    .Where(x => !string.IsNullOrWhiteSpace(x)));
            }

            listCandidates = listCandidates
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            // Nếu người dùng chỉ hỏi tiếp kiểu "còn mấy chiếc", "giá bao nhiêu",
            // không có chỉ số "đầu tiên/thứ 2/cuối", thì phải ưu tiên xe lookup gần nhất.
            bool asksGenericFollowUp =
                text.Contains("con may chiec") ||
                text.Contains("bao nhieu chiec") ||
                text.Contains("con hang") ||
                text.Contains("con khong") ||
                text.Contains("ton kho") ||
                text.Contains("gia") ||
                text.Contains("bao nhieu") ||
                text.Contains("chi tiet") ||
                text.Contains("thong tin");

            if (index < 0 && asksGenericFollowUp)
            {
                var strongName = !string.IsNullOrWhiteSpace(profile.LastResolvedProductName)
                    ? profile.LastResolvedProductName
                    : profile.LastLookupProductName;

                if (!string.IsNullOrWhiteSpace(strongName))
                    return await SearchBestProductByNameAsync(strongName);
            }

            if (index >= 0 && listCandidates.Count > 0)
            {
                string selectedByIndex;

                if (index == int.MaxValue)
                    selectedByIndex = listCandidates.Last();
                else if (index < listCandidates.Count)
                    selectedByIndex = listCandidates[index];
                else
                    selectedByIndex = listCandidates.First();

                return await SearchBestProductByNameAsync(selectedByIndex);
            }

            var selectedName = !string.IsNullOrWhiteSpace(profile.LastResolvedProductName)
                ? profile.LastResolvedProductName
                : !string.IsNullOrWhiteSpace(profile.LastLookupProductName)
                    ? profile.LastLookupProductName
                    : listCandidates.FirstOrDefault();

            if (string.IsNullOrWhiteSpace(selectedName))
                return null;

            return await SearchBestProductByNameAsync(selectedName);
        }
        private static int ExtractReferencedIndex(string message)
        {
            if (string.IsNullOrWhiteSpace(message))
                return -1;

            var text = message.Trim().ToLowerInvariant();

            if (text.Contains("đầu tiên"))
                return 0;

            if (text.Contains("thứ 2") || text.Contains("thứ hai"))
                return 1;

            return -1;
        }
        private static int ExtractReferencedIndexSafe(string message)
        {
            if (string.IsNullOrWhiteSpace(message))
                return -1;

            var text = NormalizeText(message);

            if (text.Contains("dau tien") ||
                text.Contains("thu nhat") ||
                text.Contains("xe dau") ||
                text.Contains("mau dau"))
            {
                return 0;
            }

            if (text.Contains("thu 2") ||
                text.Contains("thu hai") ||
                text.Contains("xe thu 2") ||
                text.Contains("mau thu 2"))
            {
                return 1;
            }

            if (text.Contains("thu 3") ||
                text.Contains("thu ba") ||
                text.Contains("xe thu 3") ||
                text.Contains("mau thu 3"))
            {
                return 2;
            }

            if (text.Contains("cuoi cung") ||
                text.Contains("xe cuoi") ||
                text.Contains("mau cuoi"))
            {
                return int.MaxValue;
            }

            return -1;
        }
        private async Task<ProductSummaryDto?> SearchBestProductByNameAsync(string candidate)
        {
            var searchQueries = BuildSearchQueries(candidate);

            foreach (var query in searchQueries)
            {
                var searchResult = await _toolClient.SearchProductsAsync(query, 3);
                var items = searchResult?.Items;

                if (items == null || items.Count == 0)
                    continue;

                var bestMatch = items
                    .OrderByDescending(x => ScoreProductMatch(x, candidate, query))
                    .ThenByDescending(x => x.SoLuong)
                    .FirstOrDefault();

                var bestScore = bestMatch == null ? 0 : ScoreProductMatch(bestMatch, candidate, query);

                if (bestMatch != null && bestScore >= 80)
                {
                    if (CandidateHasExtraNumber(candidate, bestMatch.Ten))
                        return null;

                    _logger.LogInformation(
                        "Product lookup resolved product. Candidate={Candidate}, Query={Query}, Resolved={ResolvedName}, Id={Id}",
                        candidate,
                        query,
                        bestMatch.Ten,
                        bestMatch.Id);

                    return bestMatch;
                }
            }

            return null;
        }
        private static bool CurrentMessageHasExtraNumberForMentionedProduct(
    string normalizedMessage,
    ParsedIntent intent)
        {
            if (intent?.MentionedProducts == null || intent.MentionedProducts.Count == 0)
                return false;

            var messageNumbers = Regex.Matches(NormalizeText(normalizedMessage), @"\d+")
                .Select(x => x.Value)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            if (messageNumbers.Count == 0)
                return false;

            foreach (var productName in intent.MentionedProducts.Where(x => !string.IsNullOrWhiteSpace(x)))
            {
                var productNumbers = Regex.Matches(NormalizeText(productName), @"\d+")
                    .Select(x => x.Value)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

                if (messageNumbers.Any(n => !productNumbers.Contains(n)))
                    return true;
            }

            return false;
        }
        private static bool CandidateHasExtraNumber(string candidate, string productName)
        {
            var candidateNumbers = Regex.Matches(NormalizeText(candidate), @"\d+")
                .Select(x => x.Value)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            if (candidateNumbers.Count == 0)
                return false;

            var productNumbers = Regex.Matches(NormalizeText(productName), @"\d+")
                .Select(x => x.Value)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            return candidateNumbers.Any(n => !productNumbers.Contains(n));
        }
        private static int ScoreProductMatch(ProductSummaryDto product, string candidate, string query)
        {
            var productName = NormalizeText(product.Ten);
            var candidateName = NormalizeText(candidate);
            var queryName = NormalizeText(query);
            var candidateCore = NormalizeText(RemoveKnownBrandPrefix(candidate));
            var productCore = NormalizeText(RemoveKnownBrandPrefix(product.Ten));

            int score = 0;

            if (string.Equals(productName, candidateName, StringComparison.OrdinalIgnoreCase)) score += 120;
            if (string.Equals(productName, queryName, StringComparison.OrdinalIgnoreCase)) score += 110;
            if (!string.IsNullOrWhiteSpace(candidateCore) && string.Equals(productCore, candidateCore, StringComparison.OrdinalIgnoreCase)) score += 95;
            if (productName.Contains(candidateName, StringComparison.OrdinalIgnoreCase)) score += 70;
            if (productName.Contains(queryName, StringComparison.OrdinalIgnoreCase)) score += 65;
            if (!string.IsNullOrWhiteSpace(candidateCore) && productCore.Contains(candidateCore, StringComparison.OrdinalIgnoreCase)) score += 60;

            var candidateTokens = Tokenize(candidateName);
            var queryTokens = Tokenize(queryName);
            var productTokens = Tokenize(productName);

            score += candidateTokens.Count(t => productTokens.Contains(t)) * 12;
            score += queryTokens.Count(t => productTokens.Contains(t)) * 8;

            var distance = LevenshteinDistance(productCore, string.IsNullOrWhiteSpace(candidateCore) ? candidateName : candidateCore);
            if (distance <= 2) score += 20;
            else if (distance <= 4) score += 10;

            return score;
        }

        private async Task SaveLookupContextAsync(
    string conversationId,
    ProductSummaryDto product,
    IEnumerable<string>? candidateNames = null)
        {
            await _conversationPreferenceService.SaveProductLookupContextAsync(
                conversationId,
                product.Id,
                product.Ten,
                candidateNames);
        }
        private async Task<string> BuildLookupReplyAsync(ProductSummaryDto product, ParsedIntent intent, string normalizedMessage)
        {
            var lookupField = intent.LookupField?.Trim().ToLowerInvariant();

            switch (lookupField)
            {
                case "price":
                    return $"**{product.Ten}** hiện có giá khoảng **{product.Gia:N0} VNĐ**.";
                case "suitability":
                    return BuildSuitabilityReply(product);
                case "stock":
                    if (product.SoLuong > 0)
                    {
                        return $"**{product.Ten}** hiện vẫn còn hàng. Số lượng trong hệ thống là **{product.SoLuong}** chiếc.";
                    }

                    return $"**{product.Ten}** hiện đang hết hàng trong dữ liệu hệ thống.";

                case "cc":
                    if (product.CC.HasValue)
                    {
                        return $"**{product.Ten}** có dung tích khoảng **{product.CC.Value} cc**.";
                    }

                    return $"Mình đã tìm thấy **{product.Ten}**, nhưng hiện dữ liệu chưa có thông tin chính xác về số cc.";

                case "installment":
                    return $"Mình nhận ra bạn đang hỏi về **trả góp** cho **{product.Ten}**. Hiện dữ liệu tra cứu chưa có bảng trả góp chi tiết, nhưng giá xe hiện tại là **{product.Gia:N0} VNĐ**. Nếu bạn muốn, mình có thể giúp bạn ước lượng mức trả trước và số tiền cần chuẩn bị ban đầu.";
                case "category":
                    return BuildCategoryAnswer(product, normalizedMessage);
                case "brand":
                    if (!string.IsNullOrWhiteSpace(product.ThuongHieu))
                        return $"**{product.Ten}** thuộc hãng **{product.ThuongHieu}**.";

                    return $"Mình tìm thấy **{product.Ten}**, nhưng hiện dữ liệu chưa có thông tin hãng rõ ràng.";

                case "abs":
                    return $"Hiện dữ liệu shop chưa có thông tin ABS/phanh ABS cho **{product.Ten}**. Bạn nên bấm gặp nhân viên để kiểm tra thông số kỹ thuật thực tế trước khi chốt.";

                case "engine_strength":
                    return BuildEngineStrengthAnswer(product);
                case "color":
                    return BuildColorReply(product);
                case "detail":
                    return BuildDetailReply(product, normalizedMessage);

                default:
                    var detail = await _toolClient.GetProductDetailAsync(product.Id);
                    return BuildDetailReply(detail ?? product, normalizedMessage);
            }
        }

        private static string? InferLookupField(string message)
        {
            if (string.IsNullOrWhiteSpace(message))
                return null;

            var text = message.Trim().ToLowerInvariant();
            if (LooksLikeCatalogBrandQuestion(text) || LooksLikeCatalogCategoryQuestion(text))
                return null;
            if (text.Contains("tư vấn") ||
    text.Contains("tu van") ||
    text.Contains("đánh giá") ||
    text.Contains("danh gia") ||
    text.Contains("review") ||
    text.Contains("có nên mua") ||
    text.Contains("co nen mua") ||
    text.Contains("nên mua") ||
    text.Contains("nen mua"))
            {
                return "detail";
            }
            if (text.Contains("trả góp") || text.Contains("tra gop") || text.Contains("góp") || text.Contains("gop"))
                return "installment";

            if (text.Contains("giá") || text.Contains("gia") || text.Contains("bao nhiêu") || text.Contains("bao nhieu"))
                return "price";

            if (text.Contains("còn hàng") || text.Contains("con hang") ||
                text.Contains("còn hàng không") || text.Contains("con hang khong") ||
                text.Contains("tồn kho") || text.Contains("ton kho") ||
                text.Contains("hết hàng") || text.Contains("het hang") ||
                text.Contains("còn không") || text.Contains("con khong") ||
                text.Contains("còn không vậy") || text.Contains("con khong vay") ||
                text.Contains("còn ko") || text.Contains("con ko") ||
                text.Contains("còn mấy chiếc") || text.Contains("con may chiec") ||
                text.Contains("bao nhiêu chiếc") || text.Contains("bao nhieu chiec"))
                return "stock";

            if (text.Contains("cc"))
                return "cc";
            if (text.Contains("loai xe") ||
      text.Contains("dong xe") ||
      text.Contains("loai gi") ||
      text.Contains("dong gi") ||
      text.Contains("xe ga") ||
    text.Contains("xe so") ||
    text.Contains("con tay") ||
    text.Contains("co phai xe ga") ||
    text.Contains("co phai xe so") ||
    text.Contains("co phai xe con tay"))
            {
                return "category";
            }
            if (text.Contains("hang nao") ||
     text.Contains("hang gi") ||
     text.Contains("cua hang") ||
     text.Contains("thuoc hang") ||
     text.Contains("xe nay cua hang") ||
     text.Contains("mau nay cua hang") ||
     text.Contains("con nay cua hang") ||
     text.Contains("cua yamaha") ||
    text.Contains("cua honda") ||
    text.Contains("cua suzuki") ||
    text.Contains("cua piaggio") ||
    text.Contains("cua sym"))
            {
                return "brand";
            }

            if (text.Contains("abs") ||
                text.Contains("phanh abs") ||
                text.Contains("chong bo cung phanh"))
            {
                return "abs";
            }

            if (text.Contains("may khoe") ||
                text.Contains("dong co khoe") ||
                text.Contains("boc khong") ||
                text.Contains("chay khoe") ||
                text.Contains("khoe khong"))
            {
                return "engine_strength";
            }
            if (text.Contains("hop voi ai") ||
    text.Contains("hop nu") ||
    text.Contains("hop voi nu") ||
    text.Contains("phu hop voi nu") ||
    text.Contains("phu hop cho nu") ||
    text.Contains("cho nu khong") ||
    text.Contains("phu hop voi ai") ||
    text.Contains("danh cho ai") ||
    text.Contains("ai nen mua") ||
    text.Contains("ai nen di") ||
    text.Contains("doi tuong nao phu hop"))
            {
                return "suitability";
            }
            if (text.Contains("mau gi") ||
    text.Contains("co mau gi") ||
    text.Contains("co mau nao") ||
    text.Contains("mau nao") ||
    text.Contains("bao nhieu mau"))
            {
                return "color";
            }
            return "detail";
        }
        private static bool LooksLikeCatalogBrandQuestion(string text)
        {
            text = NormalizeText(text);

            return text.Contains("co cac hang nao") ||
                   text.Contains("co nhung hang nao") ||
                   text.Contains("cac hang nao") ||
                   text.Contains("nhung hang nao") ||
                   text.Contains("shop ban hang nao") ||
                   text.Contains("shop co hang nao") ||
                   text.Contains("ben minh ban hang nao") ||
                   text.Contains("cua hang co hang nao") ||
                   text.Contains("danh sach hang");
        }

        private static bool LooksLikeCatalogCategoryQuestion(string text)
        {
            text = NormalizeText(text);

            return text.Contains("xe con tay co khong") ||
                   text.Contains("co xe con tay khong") ||
                   text.Contains("con tay co khong") ||
                   text.Contains("xe tay ga co khong") ||
                   text.Contains("co xe tay ga khong") ||
                   text.Contains("tay ga co khong") ||
                   text.Contains("xe so co khong") ||
                   text.Contains("co xe so khong") ||
                   text.Contains("xe so cua shop") ||
                   text.Contains("xe ga cua shop") ||
                   text.Contains("xe tay ga cua shop") ||
                   text.Contains("xe con tay cua shop");
        }
        private static string BuildDetailReply(ProductSummaryDto product, string normalizedMessage)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"**{product.Ten}** là mẫu xe thuộc hãng **{product.ThuongHieu}**, dòng **{product.Loai}**.");

            sb.AppendLine();
            sb.AppendLine("Thông tin chính:");
            sb.AppendLine($"- Giá: **{product.Gia:N0} VNĐ**");
            sb.AppendLine($"- Hãng: **{product.ThuongHieu}**");
            sb.AppendLine($"- Loại xe: **{product.Loai}**");

            if (product.CC.HasValue)
            {
                sb.AppendLine($"- Dung tích: **{product.CC.Value} cc**");
            }

            if (product.SoLuong > 0)
            {
                sb.AppendLine($"- Tồn kho: **{product.SoLuong} chiếc**");
            }
            else
            {
                sb.AppendLine("- Tình trạng: hiện đang hết hàng");
            }

            sb.AppendLine();
            sb.AppendLine(BuildProductAdvice(product));

            return sb.ToString().Trim();
        }
        private static string BuildEngineStrengthAnswer(ProductSummaryDto product)
        {
            var name = NormalizeText(product.Ten);
            var category = ResolveCanonicalCategory(product);

            if (product.CC.HasValue)
            {
                if (product.CC.Value >= 150)
                    return $"**{product.Ten}** có dung tích khoảng **{product.CC.Value} cc**, thuộc nhóm khá khỏe trong dữ liệu shop. Mẫu này hợp hơn nếu bạn ưu tiên máy mạnh và chạy đầm.";

                if (product.CC.Value >= 125)
                    return $"**{product.Ten}** có dung tích khoảng **{product.CC.Value} cc**, mức này đủ ổn cho đi lại hằng ngày và có lực hơn nhóm xe 50–110cc.";

                return $"**{product.Ten}** có dung tích khoảng **{product.CC.Value} cc**, phù hợp đi nhẹ nhàng, tiết kiệm hơn là ưu tiên máy thật khỏe.";
            }

            if (name.Contains("air blade") || name.Contains("winner") || name.Contains("exciter") || name.Contains("sh"))
                return $"**{product.Ten}** thuộc nhóm đáng xem nếu bạn ưu tiên cảm giác máy khỏe hơn, nhưng dữ liệu hiện chưa có thông số động cơ chi tiết để kết luận chính xác.";

            if (category == "xe so")
                return $"**{product.Ten}** thiên về bền bỉ, tiết kiệm và dễ sử dụng hơn là cảm giác máy bốc.";

            if (category == "xe ga")
                return $"**{product.Ten}** phù hợp đi phố và dùng hằng ngày. Hiện dữ liệu chưa đủ thông số để kết luận máy có khỏe vượt trội hay không.";

            return $"Hiện dữ liệu shop chưa có đủ thông số động cơ chi tiết cho **{product.Ten}** để đánh giá máy khỏe chính xác.";
        }
        private static string BuildProductAdvice(ProductSummaryDto product)
        {
            var name = NormalizeText(product.Ten);
            var type = NormalizeText(product.Loai);


            if (name.Contains("vision"))
                return "Điểm nổi bật: Honda Vision nhỏ gọn, dễ điều khiển, hợp đi phố, đi học hoặc đi làm hằng ngày. Mẫu này khá phù hợp với khách cần xe nhẹ, tiết kiệm và dễ sử dụng.";

            if (name.Contains("air blade"))
                return "Điểm nổi bật: Honda Air Blade có kiểu dáng thể thao, cảm giác chạy đầm hơn các mẫu xe nhỏ, phù hợp với người đi làm, thích xe ga khỏe và hiện đại hơn.";

            if (name.Contains("grande"))
                return "Điểm nổi bật: Yamaha Grande có thiết kế thanh lịch, nhẹ nhàng, hợp khách thích xe ga đẹp, dễ đi và có phong cách mềm mại.";

            if (name.Contains("latte"))
                return "Điểm nổi bật: Yamaha Latte nhỏ gọn, dễ điều khiển, phù hợp đi phố và đặc biệt hợp với khách ưu tiên xe nhẹ, dáng thanh lịch.";

            if (name.Contains("freego"))
                return "Điểm nổi bật: Yamaha Freego thực dụng, giá dễ tiếp cận, phù hợp nhu cầu đi lại hằng ngày và khách muốn xe ga trong tầm tiền vừa phải.";

            if (name.Contains("winner"))
                return "Điểm nổi bật: Honda Winner X hợp với khách thích xe côn tay, kiểu dáng thể thao, máy khỏe và cảm giác lái cá tính hơn xe tay ga.";

            if (type.Contains("tay ga") || type.Contains("xe ga"))
                return "Điểm nổi bật: mẫu xe này phù hợp đi phố, dễ sử dụng hằng ngày và tiện hơn nếu bạn ưu tiên sự thoải mái.";

            if (type.Contains("xe so"))
                return "Điểm nổi bật: mẫu xe này thiên về sự bền bỉ, tiết kiệm và chi phí sử dụng thấp.";

            if (type.Contains("con tay"))
                return "Điểm nổi bật: mẫu xe này hợp với khách thích cảm giác lái thể thao và chủ động hơn khi di chuyển.";

            return "Điểm nổi bật: mẫu xe này phù hợp để cân nhắc nếu bạn muốn xem nhanh giá, tình trạng còn hàng và so sánh thêm với các mẫu cùng tầm.";
        }
        private static string BuildProductOverview(ProductSummaryDto product)
        {
            var category = ResolveCanonicalCategory(product);

            if (category == "xe ga")
                return "mẫu xe ga thiên về sự tiện lợi, dễ dùng trong phố và hợp nhu cầu hằng ngày.";

            if (category == "xe so")
                return "mẫu xe số thực dụng, dễ bảo dưỡng và thường hợp nhu cầu đi học, đi làm tiết kiệm.";

            if (category == "con tay")
                return "mẫu côn tay thiên về cảm giác lái và phong cách thể thao hơn là sự tiện dụng thuần túy.";

            return "mẫu xe đáng cân nhắc nếu mức giá, kiểu dáng và nhu cầu sử dụng của bạn khớp với nhóm xe này.";
        }

        private static List<string> BuildProductStrengths(ProductSummaryDto product, string normalizedMessage)
        {
            var result = new List<string>();
            var category = ResolveCanonicalCategory(product);
            var name = NormalizeText(product.Ten);

            if (category == "xe ga")
            {
                result.Add("Dễ chạy trong phố, không cần sang số, hợp đi lại hằng ngày.");
                result.Add("Tiện hơn xe số nếu bạn ưu tiên sự nhàn và gọn khi di chuyển.");
            }
            else if (category == "xe so")
            {
                result.Add("Chi phí sử dụng thường dễ chịu, hợp người cần xe bền và tiết kiệm.");
                result.Add("Kết cấu đơn giản, dễ bảo dưỡng hơn nhiều mẫu xe ga.");
            }
            else if (category == "con tay")
            {
                result.Add("Cảm giác lái chủ động, dáng xe thể thao và hợp người thích xe cá tính.");
                result.Add("Phù hợp hơn nếu bạn đã quen điều khiển côn tay.");
            }
            else
            {
                result.Add("Có thông tin giá và tồn kho rõ trong hệ thống để bạn cân nhắc nhanh.");
                result.Add("Có thể dùng làm mẫu tham chiếu để so thêm theo giá, tiện ích hoặc nhu cầu đi lại.");
            }

            if (name.Contains("vision") || name.Contains("janus") || name.Contains("latte") || name.Contains("grande"))
                result.Add("Dáng xe tương đối dễ tiếp cận, hợp người muốn xe nhẹ và dễ dùng.");

            if (name.Contains("lead") || name.Contains("latte") || name.Contains("freego") || name.Contains("air blade"))
                result.Add("Đáng xem nếu bạn quan tâm đến độ tiện dụng và không gian chứa đồ.");

            if (normalizedMessage.Contains("di lam"))
                result.Add("Có thể đáp ứng nhu cầu đi làm nếu quãng đường chủ yếu trong phố và bạn ưu tiên sự ổn định.");

            if (normalizedMessage.Contains("di hoc"))
                result.Add("Có thể hợp đi học nếu bạn cần xe dễ chạy, dễ gửi và chi phí dùng hằng ngày không quá cao.");

            if (normalizedMessage.Contains("tiet kiem xang") || normalizedMessage.Contains("hao xang"))
                result.Add("Nên kiểm tra thêm mức tiêu hao thực tế, nhưng nhóm xe này có thể cân nhắc nếu bạn ưu tiên chi phí vận hành.");

            return result.Distinct(StringComparer.OrdinalIgnoreCase).Take(4).ToList();
        }

        private static List<string> BuildProductTradeoffs(ProductSummaryDto product, string normalizedMessage)
        {
            var result = new List<string>();
            var category = ResolveCanonicalCategory(product);

            if (category == "xe ga")
            {
                result.Add("Chi phí bảo dưỡng và sửa chữa thường cao hơn xe số.");
                result.Add("Nếu ưu tiên tiết kiệm tối đa, bạn nên so thêm với các mẫu xe số cùng tầm giá.");
            }
            else if (category == "xe so")
            {
                result.Add("Ít tiện ích hơn xe ga, đặc biệt là cốp và sự nhàn khi chạy phố đông.");
                result.Add("Kiểu dáng thường thực dụng hơn, không hợp nếu bạn ưu tiên vẻ hiện đại.");
            }
            else if (category == "con tay")
            {
                result.Add("Không tiện bằng xe ga/xe số phổ thông khi đi phố đông hoặc cần chở đồ.");
                result.Add("Cần quen thao tác côn, nên không phải lựa chọn nhẹ nhàng nhất cho người mới.");
            }
            else
            {
                result.Add("Nên kiểm tra thêm cảm giác ngồi, chiều cao yên và chi phí lăn bánh trước khi chốt.");
                result.Add("Thông tin mô tả chi tiết trong dữ liệu có thể chưa đủ để kết luận toàn bộ trải nghiệm thực tế.");
            }

            if (product.SoLuong <= 0)
                result.Insert(0, "Hiện dữ liệu đang báo hết hàng, nên cần kiểm tra lại trước khi quyết định.");

            if (normalizedMessage.Contains("cop rong") && !LooksLikeLargeStorageCandidate(product))
                result.Add("Nếu cốp rộng là tiêu chí chính, nên so thêm với Lead, Latte, FreeGo hoặc Air Blade.");

            return result.Distinct(StringComparer.OrdinalIgnoreCase).Take(3).ToList();
        }

        private static string? BuildCategoryAnswerLine(ProductSummaryDto product, string normalizedMessage)
        {
            var askedCategory = ResolveAskedCategory(normalizedMessage);
            if (askedCategory == null || !LooksLikeCategoryQuestion(normalizedMessage))
                return null;

            var actualCategory = ResolveCanonicalCategory(product);
            if (string.IsNullOrWhiteSpace(actualCategory))
                return null;

            var askedDisplay = DisplayCategory(askedCategory);
            var actualDisplay = DisplayCategory(actualCategory);

            if (string.Equals(actualCategory, askedCategory, StringComparison.OrdinalIgnoreCase))
                return $"Có. {product.Ten} thuộc nhóm {actualDisplay}.";

            return $"Không. {product.Ten} thuộc nhóm {actualDisplay}, không phải {askedDisplay}.";
        }

        private static bool LooksLikeCategoryQuestion(string normalizedMessage)
        {
            return normalizedMessage.Contains("co phai") ||
                   normalizedMessage.Contains("phai la") ||
                   normalizedMessage.Contains("la xe") ||
                   normalizedMessage.Contains("thuoc loai") ||
                   normalizedMessage.Contains("thuoc nhom");
        }

        private static bool LooksLikeCriterionFollowUp(string normalizedMessage)
        {
            var text = NormalizeText(normalizedMessage);

            return text.Contains("thi sao") ||
                   text.Contains("the nao") ||
                   text.Contains("hop khong") ||
                   text.Contains("hop nu") ||
                   text.Contains("hop voi nu") ||
                   text.Contains("phu hop voi nu") ||
                   text.Contains("phu hop cho nu") ||
                   text.Contains("cho nu khong") ||
                   text.Contains("on khong") ||
                   text.Contains("duoc khong") ||
                   text.Contains("di lam") ||
                   text.Contains("di hoc") ||
                   text.Contains("tiet kiem xang") ||
                   text.Contains("cop rong") ||
                   text.Contains("de di");
        }

        private static string? ResolveAskedCategory(string normalizedMessage)
        {
            if (normalizedMessage.Contains("tay ga") || normalizedMessage.Contains("xe ga") || normalizedMessage.Contains("scooter"))
                return "xe ga";

            if (normalizedMessage.Contains("xe so"))
                return "xe so";

            if (normalizedMessage.Contains("con tay") || normalizedMessage.Contains("xe con"))
                return "con tay";

            return null;
        }

        private static string ResolveCanonicalCategory(ProductSummaryDto product)
        {
            var category = NormalizeText(product.Loai);
            var name = NormalizeText(product.Ten);

            if (category.Contains("tay ga") || category.Contains("xe ga") || category.Contains("scooter") ||
                name.Contains("vision") || name.Contains("lead") || name.Contains("air blade") ||
                name.Contains("janus") || name.Contains("latte") || name.Contains("grande") ||
                name.Contains("freego") || name.Contains("address") || name.Contains("burgman") ||
                name.Contains("impulse") || name.Contains("sh ") || name.Contains("sh150") ||
                name.Contains("liberty") || name.Contains("medley") || name.Contains("zip") ||
                name.Contains("attila"))
                return "xe ga";

            if (category.Contains("xe so") || category.Contains("so") ||
                name.Contains("wave") || name.Contains("future") || name.Contains("sirius") ||
                name.Contains("jupiter") || name.Contains("smash") || name.Contains("galaxy"))
                return "xe so";

            if (category.Contains("con tay") || category.Contains("xe con") ||
                name.Contains("winner") || name.Contains("exciter") || name.Contains("raider") ||
                name.Contains("gd110") || name.Contains("husky"))
                return "con tay";

            return category;
        }

        private static string DisplayCategory(string category)
        {
            return category switch
            {
                "xe ga" => "xe tay ga",
                "xe so" => "xe số",
                "con tay" => "xe côn tay",
                _ => category
            };
        }

        private static string? BuildFitLine(ProductSummaryDto product, string normalizedMessage)
        {
            if (normalizedMessage.Contains("di lam"))
                return "hợp đi làm hằng ngày nếu bạn ưu tiên xe dễ dùng, ổn định và quãng đường không quá khắc nghiệt.";

            if (normalizedMessage.Contains("di hoc"))
                return "khá hợp đi học nếu bạn cần xe dễ chạy, dễ gửi và chi phí sử dụng vừa phải.";

            if (normalizedMessage.Contains("cop rong"))
                return LooksLikeLargeStorageCandidate(product)
                    ? "mẫu này thuộc nhóm đáng xem khi bạn cần cốp/tiện ích tốt hơn."
                    : "mẫu này không phải lựa chọn mạnh nhất về cốp, nên nên so thêm vài mẫu thiên tiện dụng.";

            if (normalizedMessage.Contains("tiet kiem xang") || normalizedMessage.Contains("hao xang"))
                return LooksLikeFuelSavingCandidate(product)
                    ? "mẫu này khá đáng cân nhắc nếu bạn ưu tiên tiết kiệm xăng."
                    : "nên so thêm với các mẫu xe số hoặc xe phổ thông tiết kiệm hơn nếu đây là tiêu chí số một.";

            if (normalizedMessage.Contains("de chong chan") || normalizedMessage.Contains("yen thap") || normalizedMessage.Contains("de di"))
                return LooksLikeLowSeatCandidate(product)
                    ? "mẫu này khá dễ tiếp cận nếu bạn ưu tiên dễ điều khiển và dễ chống chân."
                    : "bạn nên thử chiều cao yên thực tế trước, vì tiêu chí dễ chống chân phụ thuộc dáng người.";

            return null;
        }

        private static bool LooksLikeLargeStorageCandidate(ProductSummaryDto product)
        {
            var name = NormalizeText(product.Ten);
            return name.Contains("lead") || name.Contains("latte") || name.Contains("freego") || name.Contains("air blade");
        }

        private static bool LooksLikeFuelSavingCandidate(ProductSummaryDto product)
        {
            var name = NormalizeText(product.Ten);
            return name.Contains("vision") || name.Contains("wave") || name.Contains("future") || name.Contains("sirius") || name.Contains("janus");
        }

        private static bool LooksLikeLowSeatCandidate(ProductSummaryDto product)
        {
            var name = NormalizeText(product.Ten);
            return name.Contains("vision") || name.Contains("janus") || name.Contains("latte") || name.Contains("zip");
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
        private static string BuildCategoryAnswer(ProductSummaryDto product, string message)
        {
            var text = NormalizeText(message);
            var actualType = NormalizeText(product.Loai);

            string? askedType = null;
            string? askedDisplay = null;

            if (text.Contains("con tay"))
            {
                askedType = "con tay";
                askedDisplay = "xe côn tay";
            }
            else if (text.Contains("xe so"))
            {
                askedType = "xe so";
                askedDisplay = "xe số";
            }
            else if (text.Contains("xe ga") || text.Contains("tay ga"))
            {
                askedType = "tay ga";
                askedDisplay = "xe ga";
            }

            if (string.IsNullOrWhiteSpace(askedType))
                return $"**{product.Ten}** thuộc dòng **{product.Loai}**.";

            bool isMatch =
                actualType.Contains(askedType) ||
                (askedType == "tay ga" && actualType.Contains("xe ga"));

            if (isMatch)
                return $"Đúng rồi, **{product.Ten}** thuộc dòng **{product.Loai}**.";

            return $"Không, **{product.Ten}** không phải {askedDisplay}. Mẫu này thuộc dòng **{product.Loai}**.";
        }
        private static string NormalizeText(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return string.Empty;

            return text.Trim().ToLowerInvariant()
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
        }

        private static string RemoveKnownBrandPrefix(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return string.Empty;

            var value = text.Trim();
            var lower = value.ToLowerInvariant();

            string[] prefixes = { "honda ", "yamaha ", "suzuki ", "piaggio ", "sym " };
            foreach (var prefix in prefixes)
            {
                if (lower.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return value.Substring(prefix.Length).Trim();
            }

            return value;
        }

        private static HashSet<string> Tokenize(string text)
        {
            return text
                .Split(new[] { ' ', '-', '_', '.', ',' }, StringSplitOptions.RemoveEmptyEntries)
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        private static int LevenshteinDistance(string a, string b)
        {
            a ??= string.Empty;
            b ??= string.Empty;

            var dp = new int[a.Length + 1, b.Length + 1];

            for (int i = 0; i <= a.Length; i++) dp[i, 0] = i;
            for (int j = 0; j <= b.Length; j++) dp[0, j] = j;

            for (int i = 1; i <= a.Length; i++)
            {
                for (int j = 1; j <= b.Length; j++)
                {
                    int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                    dp[i, j] = Math.Min(
                        Math.Min(dp[i - 1, j] + 1, dp[i, j - 1] + 1),
                        dp[i - 1, j - 1] + cost);
                }
            }

            return dp[a.Length, b.Length];
        }
        private static bool HasExplicitProductSignal(string normalizedMessage, ParsedIntent intent)
        {
            if (intent.MentionedProducts != null &&
                intent.MentionedProducts.Any(x => !string.IsNullOrWhiteSpace(x)))
            {
                return true;
            }

            var productFromText = DetectProductNameFromText(normalizedMessage);
            if (!string.IsNullOrWhiteSpace(productFromText))
                return true;

            var unknownCandidate = ExtractUnknownProductCandidate(normalizedMessage);
            return !string.IsNullOrWhiteSpace(unknownCandidate);
        }
        private static string? ExtractUnknownProductCandidate(string? message)
        {
            if (string.IsNullOrWhiteSpace(message))
                return null;

            var text = NormalizeText(message);

            var patterns = new[]
            {
        @"^(?:xe\s+)?(?<name>[a-z0-9\s]{2,50})\s+(?:co|con)\s+khong$",
        @"^(?:co|con)\s+(?:xe\s+)?(?<name>[a-z0-9\s]{2,50})\s+khong$"
    };

            foreach (var pattern in patterns)
            {
                var match = Regex.Match(text, pattern, RegexOptions.IgnoreCase);
                if (!match.Success)
                    continue;

                var name = match.Groups["name"].Value.Trim();

                if (string.IsNullOrWhiteSpace(name))
                    continue;

                if (IsGenericLookupWord(name))
                    continue;

                return name;
            }

            return null;
        }

        private static bool IsGenericLookupWord(string value)
        {
            value = NormalizeText(value);

            var genericWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "nao",
        "gi",
        "xe nao",
        "mau nao",
        "hang nao",
        "san pham nao",
        "shop",
        "cua hang"
    };

            return genericWords.Contains(value);
        }

        private static bool HasAnyRecentProductContext(CustomerPreferenceProfile profile)
        {
            return !string.IsNullOrWhiteSpace(profile.LastLookupProductName) ||
                   profile.LastLookupProductId.HasValue ||
                   profile.LastRecommendedProducts?.Count > 0 ||
                   profile.CurrentRecommendedProducts?.Count > 0 ||
                   profile.LastMentionedProducts?.Count > 0;
        }
        private static bool LooksLikeLookupFieldQuestion(string message)
        {
            if (string.IsNullOrWhiteSpace(message))
                return false;

            var text = NormalizeText(message);

            string[] keywords = new[]
 {
    "hang nao",
    "hang gi",
    "cua hang nao",
    "thuoc hang nao",
    "loai xe gi",
    "dong xe gi",
    "loai gi",
    "dong gi",
    "xe ga hay xe so",
    "co abs khong",
    "phanh abs",
    "mau gi",
    "co mau nao",
    "gia bao nhieu",
    "ton kho",
    "con may chiec",
    "may cc",
    "bao nhieu cc",
    "dong co",
    "may khoe",
    "khoe khong",
    "tiet kiem xang khong",
    "co mau gi",
"mau nao",
"bao nhieu mau"
};

            return keywords.Any(k => text.Contains(k));
        }
        private static string BuildColorReply(ProductSummaryDto product)
        {
            var color = GetProductColorText(product);

            if (!string.IsNullOrWhiteSpace(color))
            {
                return $"**{product.Ten}** hiện có các màu: **{color}**.";
            }

            return $"Hiện dữ liệu shop chưa có thông tin màu cho **{product.Ten}**. Bạn có thể bấm **Gặp nhân viên** để kiểm tra màu thực tế.";
        }

        private static string? GetProductColorText(ProductSummaryDto product)
        {
            var propertyNames = new[]
            {
        "MauSac",
        "Mau",
        "MauXe",
        "Colors",
        "Color",
        "DanhSachMau"
    };

            foreach (var propertyName in propertyNames)
            {
                var prop = product.GetType().GetProperty(propertyName);
                if (prop == null) continue;

                var value = prop.GetValue(product)?.ToString();

                if (!string.IsNullOrWhiteSpace(value))
                    return value;
            }

            return null;
        }
        private static string BuildSuitabilityReply(ProductSummaryDto product)
        {
            var name = product.Ten ?? "Mẫu xe này";
            var category = ResolveCanonicalCategory(product);
            var reasons = new List<string>();

            if (category == "xe ga")
            {
                reasons.Add("người cần xe dễ đi trong phố");
                reasons.Add("người ưu tiên sự tiện lợi khi đi học hoặc đi làm hằng ngày");
            }
            else if (category == "xe so")
            {
                reasons.Add("người cần xe bền, tiết kiệm và chi phí sử dụng thấp");
                reasons.Add("sinh viên hoặc người đi lại nhiều hằng ngày");
            }
            else if (category == "con tay")
            {
                reasons.Add("người thích cảm giác lái thể thao và chủ động hơn khi điều khiển xe");
            }

            if (product.Gia > 0 && product.Gia <= 35_000_000)
            {
                reasons.Add("người muốn mua xe trong tầm giá dễ tiếp cận");
            }
            else if (product.Gia >= 45_000_000)
            {
                reasons.Add("người muốn xe mạnh hơn, cao cấp hơn hoặc có trải nghiệm tốt hơn");
            }

            if (reasons.Count == 0)
            {
                reasons.Add("người cần một mẫu xe phù hợp nhu cầu đi lại hằng ngày");
            }

            return $"**{name}** phù hợp với:\n" +
                   string.Join("\n", reasons.Distinct().Select(x => $"- {x}")) +
                   "\n\nBạn có thể hỏi thêm về giá, tồn kho, màu sắc hoặc máy khỏe không để cân nhắc kỹ hơn.";
        }
        private static bool LooksLikePureLookupFollowUp(string message)
        {
            var text = NormalizeText(message);

            return
                text.Contains("xe nay thuoc loai gi") ||
                text.Contains("mau nay thuoc loai gi") ||
                text.Contains("con nay thuoc loai gi") ||
                text.Contains("thuoc loai gi") ||
                text.Contains("dong xe gi") ||
                text.Contains("loai xe gi") ||
                text.Contains("may khoe khong") ||
                text.Contains("dong co khoe khong") ||
                text.Contains("chay khoe khong") ||
                text.Contains("boc khong") ||
                text.Contains("tiet kiem xang khong");
        }
    }
}
