using System.Text;
using System.Text.RegularExpressions;
using Chatbot.API.Helpers;
using Chatbot.API.Models.Intent;
using Chatbot.API.Models.Responses;
using Chatbot.API.Models.ToolApi;
using Chatbot.API.Services.Interfaces;

namespace Chatbot.API.Services
{
    public class CompareService : ICompareService
    {
        private readonly IWebBanXeMayToolClient _toolClient;
        private readonly IConversationPreferenceService _conversationPreferenceService;
        private readonly ILogger<CompareService> _logger;
        private readonly IRagService _ragService;
        private static readonly Dictionary<string, string> ProductAliases =
            new(StringComparer.OrdinalIgnoreCase)
            {
                ["vision"] = "Honda Vision",
                ["vison"] = "Honda Vision",
                ["visison"] = "Honda Vision",
                ["vission"] = "Honda Vision",

                ["air blade"] = "Honda Air Blade",
                ["airblade"] = "Honda Air Blade",
                ["ab"] = "Honda Air Blade",

                ["freego"] = "Yamaha Freego",
                ["latte"] = "Yamaha Latte",
                ["grande"] = "Yamaha Grande",
                ["janus"] = "Yamaha Janus",

                ["zip"] = "Piaggio Zip 100",
                ["zip 100"] = "Piaggio Zip 100",

                ["future"] = "Honda Future",
                ["wave"] = "Honda Wave",
                ["lead"] = "Honda Lead",
                ["vario"] = "Honda Vario",
                ["winner"] = "Honda Winner X",
                ["winner x"] = "Honda Winner X",
                ["pcx"] = "Honda PCX",
                ["sh"] = "Honda SH 150i",

                ["sirius"] = "Yamaha Sirius",
                ["exciter"] = "Yamaha Exciter",

                ["address"] = "Suzuki Address 110",
                ["impulse"] = "Suzuki Impulse 125",

                ["attila"] = "SYM Attila Venus",
                ["attila venus"] = "SYM Attila Venus",
                ["shark"] = "SYM Shark Mini",
                ["shark mini"] = "SYM Shark Mini"
            };

        public CompareService(
         IWebBanXeMayToolClient toolClient,
         IConversationPreferenceService conversationPreferenceService,
         ILogger<CompareService> logger,
         IRagService ragService)
        {
            _toolClient = toolClient;
            _conversationPreferenceService = conversationPreferenceService;
            _logger = logger;
            _ragService = ragService;
        }

        public async Task<ChatResponse?> CompareAsync(
            string conversationId,
            string normalizedMessage,
            ParsedIntent intent,
            CustomerPreferenceProfile profile)
        {
            var effectiveIntent = intent ?? new ParsedIntent();
            var effectiveProfile = profile ?? new CustomerPreferenceProfile();
            if (LooksLikeAlternativeOptionRequest(normalizedMessage))
            {
                return null;
            }
            if (LooksLikePickOneRequest(normalizedMessage) &&
           !(effectiveProfile.HasActiveCompareContext &&
             effectiveProfile.LastComparedProducts != null &&
             effectiveProfile.LastComparedProducts.Count >= 2))
            {
                return null;
            }
            bool wantsCompareAll = LooksLikeCompareAllRequest(normalizedMessage);
            if (LooksLikeAlternativeRecommendationRequest(normalizedMessage) &&
     !LooksLikeComparePriceFollowUp(normalizedMessage, effectiveIntent, effectiveProfile))
            {
                return null;
            }
            var targetNames = ResolveComparisonTargets(effectiveIntent, effectiveProfile, normalizedMessage);
            var unknownTarget = ExtractUnknownComparisonTarget(normalizedMessage, targetNames);
            if (targetNames.Count == 1 && !string.IsNullOrWhiteSpace(unknownTarget))
            {
                targetNames.Add(unknownTarget);
            }
            if (targetNames.Count < 2 &&
    HasOrdinalReferenceInMessage(normalizedMessage) &&
    (profile?.LastRecommendedProducts == null || profile.LastRecommendedProducts.Count == 0))
            {
                return new ChatResponse
                {
                    Success = true,
                    ConversationId = conversationId,
                    UsedAI = false,
                    Reply = "Mình chưa có danh sách xe trước đó để hiểu “xe thứ 1”, “xe thứ 2”. Bạn hãy nói tên xe cụ thể, ví dụ: “so sánh Vision với Freego”, hoặc để mình tư vấn vài mẫu trước nhé."
                };
            }
           _logger.LogInformation(
                "Compare targets resolved. ConversationId={ConversationId}, CompareAll={CompareAll}, Feature={Feature}, RawMentionedProducts={RawMentionedProducts}, FinalTargets={FinalTargets}, LastRecommended={LastRecommended}, LastCompared={LastCompared}",
                conversationId,
                wantsCompareAll,
                DetectFeature(normalizedMessage),
                effectiveIntent.MentionedProducts != null ? string.Join(", ", effectiveIntent.MentionedProducts) : "(null)",
                string.Join(", ", targetNames),
                effectiveProfile.LastRecommendedProducts == null ? "(null)" : string.Join(", ", effectiveProfile.LastRecommendedProducts),
                effectiveProfile.LastComparedProducts == null ? "(null)" : string.Join(", ", effectiveProfile.LastComparedProducts));
            bool isFollowUpCompare =
                effectiveProfile.HasActiveCompareContext &&
                effectiveProfile.LastComparedProducts != null &&
                effectiveProfile.LastComparedProducts.Count >= 2 &&
                (effectiveIntent.MentionedProducts == null || effectiveIntent.MentionedProducts.Count < 2);

            bool shouldForceFullCompareReply = LooksLikeFullCompareQuestion(normalizedMessage);
            if (targetNames.Count > 3 &&
   !LooksLikeCompareAllRequest(normalizedMessage) &&
   !HasOrdinalReferenceInMessage(normalizedMessage) &&
   !HasExplicitProductNameInMessage(normalizedMessage))
            {
                return new ChatResponse
                {
                    Success = true,
                    ConversationId = conversationId,
                    UsedAI = false,
                    Reply = "Mình đang có nhiều mẫu trong danh sách vừa gợi ý. Bạn muốn mình so sánh 2 xe đầu, so sánh cả 3 mẫu, hay chỉ định rõ 2 mẫu muốn so sánh?"
                };
            }
            if (targetNames.Count < 2)
            {
                return new ChatResponse
                {
                    Success = true,
                    ConversationId = conversationId,
                    UsedAI = false,
                    Reply = "Mình cần ít nhất 2 mẫu xe để so sánh. Bạn có thể nói rõ như \"Vision với Latte\" hoặc \"Freego với Air Blade\" nhé."
                };
            }

            var matchedProducts = new List<ProductSummaryDto>();
            foreach (var target in targetNames)
            {
                var match = await FindBestMatchAsync(target);
                if (match != null && !matchedProducts.Any(x => string.Equals(x.Ten, match.Ten, StringComparison.OrdinalIgnoreCase)))
                {
                    matchedProducts.Add(match);
                }
            }

            if (matchedProducts.Count < 2)
            {
                var foundProducts = matchedProducts
                    .Where(x => !string.IsNullOrWhiteSpace(x.Ten))
                    .Select(x => x.Ten)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                var missingTargets = targetNames
                    .Where(x => !foundProducts.Contains(x, StringComparer.OrdinalIgnoreCase))
                    .ToList();
                if (matchedProducts.Count == 1)
                {
                    var found = matchedProducts[0];
                    var missingName = missingTargets.FirstOrDefault() ?? "mẫu xe còn lại";

                    return new ChatResponse
                    {
                        Success = true,
                        ConversationId = conversationId,
                        UsedAI = false,
                        Reply =
                            $"Mình chưa có dữ liệu chi tiết cho **{missingName}** trong hệ thống hiện tại, nên chưa thể so sánh chính xác với **{found.Ten}**.\n\n" +
                            $"Bạn muốn mình:\n" +
                            $"- gợi ý một mẫu xe tương đương để so sánh với **{found.Ten}**\n" +
                            $"- hoặc xem nhanh chi tiết **{found.Ten}** trước?"
                    };
                }

                return new ChatResponse
                {
                    Success = true,
                    ConversationId = conversationId,
                    UsedAI = false,
                    Reply = "Hiện tại mình chưa tìm thấy đủ thông tin về các mẫu bạn muốn so sánh trong hệ thống. Bạn có thể đổi sang mẫu khác hoặc để mình gợi ý xe tương đương nhé."
                };
            }

            var comparedTargets = matchedProducts
                .Select(x => x.Ten)
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            await _conversationPreferenceService.SetComparedProductsAsync(conversationId, comparedTargets);

            var latestProfile = await _conversationPreferenceService.GetAsync(conversationId);
            latestProfile.LastComparedProducts.Clear();
            latestProfile.LastComparedProducts.AddRange(comparedTargets);
            latestProfile.HasActiveCompareContext = comparedTargets.Count >= 2;
            latestProfile.ActiveFlow = ChatFlowType.Compare;
            latestProfile.HasActiveRecommendationContext = false;
            latestProfile.UpdatedAtUtc = DateTime.UtcNow;
            var resolvedFeatureForMulti =
           ResolveComparisonFeature(effectiveIntent, normalizedMessage)
           ?? DetectFeature(normalizedMessage)
           ?? InferFeatureFromMessageOnly(normalizedMessage);

            // XỬ LÝ KHI SO SÁNH TỪ 3 XE TRỞ LÊN
            if (matchedProducts.Count >= 3)
            {
                // Trường hợp 1: Có tiêu chí rõ ràng -> Dùng logic chấm điểm xếp hạng
                if (!string.IsNullOrWhiteSpace(resolvedFeatureForMulti))
                {
                    var ranked = matchedProducts
                        .Select(p => ScoreForCompare(p, resolvedFeatureForMulti, effectiveIntent, effectiveProfile, normalizedMessage))
                        .OrderByDescending(x => x.Score)
                        .ToList();

                    effectiveProfile.LastComparisonFeature = resolvedFeatureForMulti;
                    effectiveIntent.ComparisonFeature = resolvedFeatureForMulti;

                    await _conversationPreferenceService.SetComparedProductsAsync(
                        conversationId,
                        ranked.Select(x => x.Product.Ten!).ToList());

                    var winner = ranked.First();

                    var lines = new List<string>
                    {
                       $"Mình đánh giá nhanh {matchedProducts.Count} mẫu vừa tư vấn theo tiêu chí **{BuildFeatureLabel(resolvedFeatureForMulti)}**:",
                       ""
                    };

                    foreach (var item in ranked)
                    {
                        lines.Add(BuildFitLevelLine(item));
                    }

                    lines.Add("");
                    lines.Add($"→ Nếu chọn theo tiêu chí này, mình nghiêng về **{winner.Product.Ten}** nhất.");

                    return new ChatResponse
                    {
                        Success = true,
                        ConversationId = conversationId,
                        UsedAI = false,
                        Reply = string.Join("\n", lines),
                        Products = ranked.Select(x => ChatProductCardMapper.Map(x.Product)).ToList()
                    };
                }

                // Trường hợp 2: Không có tiêu chí rõ (hoặc wantsCompareAll) -> Trả về bảng Markdown
                return new ChatResponse
                {
                    Success = true,
                    ConversationId = conversationId,
                    UsedAI = false,
                    Reply = BuildCompareAllReply(matchedProducts, normalizedMessage, effectiveIntent, effectiveProfile),
                    Products = matchedProducts.Select(ChatProductCardMapper.Map).ToList()
                };
            }

            // XỬ LÝ KHI CÓ CHÍNH XÁC 2 XE
            var first = matchedProducts[0];
            var second = matchedProducts[1];
            
            // Dùng effectiveIntent thay vì intent
            var resolvedFeatureEarly = ResolveComparisonFeature(effectiveIntent, normalizedMessage)
                           ?? DetectFeature(normalizedMessage)
                           ?? InferFeatureFromMessageOnly(normalizedMessage);

            if (LooksLikeRemoveWeakRequest(normalizedMessage))
            {
                var stronger = PickStrongerProduct(first, second);
                var weaker = stronger.Id == first.Id ? second : first;

                await _conversationPreferenceService.SetComparedProductsAsync(
                    conversationId,
                    new List<string> { stronger.Ten! });

                return new ChatResponse
                {
                    Success = true,
                    ConversationId = conversationId,
                    UsedAI = false,
                    Reply =
                        $"Mình sẽ **loại {weaker.Ten}** vì mẫu này thiên về đi phố nhẹ nhàng hơn, không nổi bật bằng **{stronger.Ten}** về độ khỏe/máy bốc.\n\n" +
                        $"Nếu giữ lại 1 mẫu trong nhóm này thì mình nghiêng về **{stronger.Ten}**.",
                    Products = new List<ChatProductCard>
                    {
                        ChatProductCardMapper.Map(stronger)
                    }
                };
            }

// Dùng effectiveIntent an toàn
            var questionKind = DetectCompareQuestionKind(normalizedMessage, effectiveIntent);

            string? ragContext = null;

            if (ShouldUseRagForCompare(normalizedMessage))
            {
                try
                {
                    var ragQuery = BuildRagCompareQuery(first, second, effectiveIntent, effectiveProfile, normalizedMessage);
                    var ragResult = await _ragService.QueryAsync(ragQuery, topK: 4);

                    if (ragResult?.Success == true && !string.IsNullOrWhiteSpace(ragResult.Context))
                    {
                        ragContext = ragResult.Context;
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "RAG compare failed. ConversationId: {ConversationId}", conversationId);
                }
            }

            // Dùng biến đã tính toán ở phía trên cho tối ưu hiệu năng
            var resolvedFeature = resolvedFeatureEarly;

            _logger.LogInformation(
                "Compare feature resolved. ConversationId={ConversationId}, Message={Message}, RawComparisonFeature={RawComparisonFeature}, ResolvedFeature={ResolvedFeature}",
                conversationId,
                normalizedMessage,
                effectiveIntent.ComparisonFeature,
                resolvedFeature);

            // Gộp 2 lệnh if lặp lại thành 1, và đổi sang biến effective
            if (!string.IsNullOrWhiteSpace(resolvedFeature))
            {
                effectiveProfile.LastComparisonFeature = resolvedFeature; 
                effectiveIntent.ComparisonFeature = resolvedFeature;
            }

            string reply = questionKind == CompareQuestionKind.Price
                ? BuildPriceCompareReply(first, second)
                : BuildDeterministicCompareReply(
                    first,
                    second,
                    effectiveIntent,    // Dùng biến an toàn
                    effectiveProfile,   // Dùng biến an toàn
                    normalizedMessage,
                    ragContext,
                    isFollowUpCompare && !shouldForceFullCompareReply,
                    resolvedFeature);   // Kế thừa tham số thứ 8 từ nhánh HEAD

            return new ChatResponse
            {
                Success = true,
                ConversationId = conversationId,
                UsedAI = false,
                Reply = reply,
                Products = new List<ChatProductCard>
                {
                    ChatProductCardMapper.Map(first),
                    ChatProductCardMapper.Map(second)
                }
            };
        }

        private static bool LooksLikeCompareAllRequest(string message)
        {
            if (string.IsNullOrWhiteSpace(message))
                return false;

            var text = NormalizeText(message);

            bool hasCompareSignal =
               text.Contains("so sanh") ||
text.Contains("uu nhuoc") ||
text.Contains("uu diem") ||
text.Contains("nhuoc diem") ||
text.Contains("khac nhau") ||
text.Contains("tot hon");

            bool hasAllSignal =
                text.Contains("tat ca") ||
                text.Contains("het") ||
                text.Contains("cac mau tren") ||
                text.Contains("cac mau xe tren") ||
                text.Contains("cac xe tren") ||
                text.Contains("nhung mau tren") ||
                text.Contains("may mau tren") ||
                text.Contains("ben tren") ||
                text.Contains("vua dua") ||
                text.Contains("vua goi y") ||
                text.Contains("cac mau xe tren") ||
text.Contains("cac mau tren") ||
text.Contains("cac xe tren") ||
text.Contains("nhung mau xe tren") ||
text.Contains("nhung mau tren") ||
text.Contains("may mau tren") ||
text.Contains("cac mau vua goi y") ||
text.Contains("cac xe vua goi y") ||
text.Contains("cac mau vua tu van") ||
text.Contains("cac xe vua tu van")
|| text.Contains("ca 3")
|| text.Contains("ca 4") ||
                text.Contains("vua roi");
            bool shortCompareAllAnswer =
    text == "ca 3" ||
    text == "ca ba" ||
    text == "ca 3 mau" ||
    text == "ca ba mau" ||
    text == "ca 3 xe" ||
    text == "ca ba xe" ||
    text == "3 mau" ||
    text == "3 xe" ||
    text == "so sanh ca 3" ||
    text == "so sanh ca ba";

            if (shortCompareAllAnswer)
                return true;
            return hasCompareSignal && hasAllSignal;
        }
        private static bool LooksLikeFullCompareQuestion(string message)
        {
            if (string.IsNullOrWhiteSpace(message))
                return false;

            var text = NormalizeText(message);
            return
                (text.Contains(" voi ") || text.Contains(" va ") || text.Contains(" hay ")) &&
                (text.Contains("cai nao") || text.Contains("xe nao") || text.Contains("mau nao") ||
                 text.Contains("on hon") || text.Contains("tot hon") || text.Contains("hop hon"));
        }

        private async Task<ProductSummaryDto?> FindBestMatchAsync(string productName)
        {
            if (string.IsNullOrWhiteSpace(productName))
                return null;

            var normalizedCandidate = NormalizeProductCandidate(productName);
            var coreNormalized = ExtractCoreName(normalizedCandidate);
            var coreRaw = ExtractCoreName(productName);

            var searchTerms = new List<string?>
            {
                normalizedCandidate,
                productName,
                coreNormalized,
                coreRaw
            };

            foreach (var token in TokenizeForSearch(normalizedCandidate))
                searchTerms.Add(token);

            foreach (var token in TokenizeForSearch(productName))
                searchTerms.Add(token);

            var distinctTerms = searchTerms
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var allItems = new List<ProductSummaryDto>();

            foreach (var term in distinctTerms)
            {
                var result = await _toolClient.SearchProductsAsync(term!, 12);

                if (result?.Items == null || !result.Items.Any())
                    continue;

                var exact = result.Items.FirstOrDefault(x =>
                    string.Equals(
                        NormalizeText(x.Ten ?? string.Empty),
                        NormalizeText(productName),
                        StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(
                        NormalizeText(x.Ten ?? string.Empty),
                        NormalizeText(normalizedCandidate),
                        StringComparison.OrdinalIgnoreCase));

                if (exact != null)
                    return exact;

                allItems.AddRange(result.Items);
            }

            var candidates = allItems
                .Where(x => !string.IsNullOrWhiteSpace(x.Ten))
                .GroupBy(x => x.Ten, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.OrderByDescending(x => x.SoLuong).First())
                .ToList();

            if (!candidates.Any())
                return null;

            var ranked = candidates
                .Select(x => new { Product = x, Score = ScoreProductMatch(x, productName, normalizedCandidate) })
                .OrderByDescending(x => x.Score)
                .ThenByDescending(x => x.Product.SoLuong)
                .ToList();

            var best = ranked.FirstOrDefault();
            if (best == null || best.Score < 45)
                return null;

            return best.Product;
        }

        private static int ScoreProductMatch(ProductSummaryDto product, string rawName, string normalizedCandidate)
        {
            var productName = NormalizeText(product.Ten ?? string.Empty);
            var raw = NormalizeText(rawName);
            var normalized = NormalizeText(normalizedCandidate);
            var coreNormalized = ExtractCoreName(normalized);
            var coreRaw = ExtractCoreName(raw);

            int score = 0;

            if (string.Equals(productName, normalized, StringComparison.OrdinalIgnoreCase)) score += 140;
            if (string.Equals(productName, raw, StringComparison.OrdinalIgnoreCase)) score += 130;
            if (!string.IsNullOrWhiteSpace(coreNormalized) && string.Equals(productName, coreNormalized, StringComparison.OrdinalIgnoreCase)) score += 120;

            if (productName.Contains(normalized, StringComparison.OrdinalIgnoreCase)) score += 90;
            if (productName.Contains(raw, StringComparison.OrdinalIgnoreCase)) score += 80;
            if (!string.IsNullOrWhiteSpace(coreNormalized) && productName.Contains(coreNormalized, StringComparison.OrdinalIgnoreCase)) score += 70;
            if (!string.IsNullOrWhiteSpace(coreRaw) && productName.Contains(coreRaw, StringComparison.OrdinalIgnoreCase)) score += 60;

            var candidateTokens = TokenizeForSearch(normalized)
                .Concat(TokenizeForSearch(raw))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            foreach (var token in candidateTokens)
            {
                if (productName.Contains(token, StringComparison.OrdinalIgnoreCase))
                    score += 18;
            }

            var distance = LevenshteinDistance(productName, normalized);
            score += Math.Max(0, 24 - distance * 2);

            return score;
        }

        private static IEnumerable<string> TokenizeForSearch(string text)
        {
            var normalized = NormalizeText(text);
            return normalized
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Where(x => x.Length >= 3 && x is not ("honda" or "yamaha" or "suzuki" or "piaggio" or "sym"));
        }

        private static List<string> ResolveComparisonTargets(
        ParsedIntent intent,
        CustomerPreferenceProfile profile,
        string message)
        {
            var candidates = new List<string>();

            var ordinalProducts = ResolveOrdinalProductReferences(message, profile);

            if (ordinalProducts.Count > 0)
                candidates.AddRange(ordinalProducts);

            bool hasOrdinalReference = ordinalProducts.Count > 0;
            bool wantsCompareAll = LooksLikeCompareAllRequest(message);

            if (hasOrdinalReference && ordinalProducts.Count >= 2)
            {
                return ordinalProducts
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .Select(NormalizeProductCandidate)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Take(2)
                    .ToList();
            }

            bool explicitProductMention = HasExplicitProductNameInMessage(message);

            var resolvedFeatureForTarget =
                DetectFeature(message) ??
                ResolveComparisonFeature(intent, message) ??
                InferFeatureFromMessageOnly(message);

            bool featureFollowUp = resolvedFeatureForTarget != null;

            if (!wantsCompareAll)
            {
                var referencedRecommendedProducts = ResolveRecommendationListReferences(message, profile);
                if (referencedRecommendedProducts.Count > 0)
                {
                    candidates.AddRange(referencedRecommendedProducts);
                }
            }


            // 2. Lấy logic Fallback từ nhánh HEAD: Trả lời tiếp nối khi hỏi trống không về tính năng
            if (candidates.Count == 0 &&
                !wantsCompareAll &&
                featureFollowUp &&
                !explicitProductMention)
            {
                if (profile?.CurrentRecommendedProducts != null &&
     profile.CurrentRecommendedProducts.Count >= 2)
                {
                    return profile.CurrentRecommendedProducts
                        .Where(x => !string.IsNullOrWhiteSpace(x))
                        .Select(NormalizeProductCandidate)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Take(3)
                        .ToList();
                }

                if (profile?.HasActiveCompareContext == true &&
                    profile.LastComparedProducts != null &&
                    profile.LastComparedProducts.Count >= 2)
                {
                    return profile.LastComparedProducts
                        .Where(x => !string.IsNullOrWhiteSpace(x))
                        .Select(NormalizeProductCandidate)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Take(3)
                        .ToList();
                }

                var activeRecommendationList =
     profile?.CurrentRecommendedProducts != null && profile.CurrentRecommendedProducts.Count >= 2
         ? profile.CurrentRecommendedProducts
         : profile?.LastRecommendedProducts != null && profile.LastRecommendedProducts.Count >= 2
             ? profile.LastRecommendedProducts
             : profile?.BaseRecommendedProducts != null && profile.BaseRecommendedProducts.Count >= 2
                 ? profile.BaseRecommendedProducts
                 : new List<string>();

                if (activeRecommendationList.Count >= 2)
                {
                    return activeRecommendationList
                        .Where(x => !string.IsNullOrWhiteSpace(x))
                        .Select(NormalizeProductCandidate)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Take(3)
                        .ToList();
                }
            }

            if (wantsCompareAll)
            {
                if (profile?.CurrentRecommendedProducts != null && profile.CurrentRecommendedProducts.Count >= 2)
                    candidates.AddRange(profile.CurrentRecommendedProducts);
                var compareAllProducts = candidates
    .Where(x => !string.IsNullOrWhiteSpace(x))
    .Select(NormalizeProductCandidate)
    .Take(5)
    .ToList();

                return compareAllProducts;
            }

            if (intent?.MentionedProducts != null &&
    intent.MentionedProducts.Count > 0 &&
    (!hasOrdinalReference || ordinalProducts.Count < 2))
            {
                candidates.AddRange(intent.MentionedProducts);
            }
            if (candidates.Count == 1 && LooksLikeCompareWithContext(message))
            {
                var lastLookup = FirstNonEmpty(
                    profile?.LastResolvedProductName,
                    profile?.LastLookupProductName);

                if (!string.IsNullOrWhiteSpace(lastLookup) &&
                    !candidates.Any(x =>
                        string.Equals(
                            NormalizeText(x),
                            NormalizeText(lastLookup),
                            StringComparison.OrdinalIgnoreCase)))
                {
                    candidates.Insert(0, lastLookup);
                }
            }
            if (!wantsCompareAll)
            {
                if (candidates.Count < 2 &&
                    profile?.LastComparedProducts != null &&
                    profile.LastComparedProducts.Count >= 2)
                {
                    candidates.AddRange(profile.LastComparedProducts);
                }

                if (candidates.Count < 2 &&
                    profile?.LastMentionedProducts != null &&
                    profile.LastMentionedProducts.Count >= 2)
                {
                    candidates.AddRange(profile.LastMentionedProducts);
                }

                if (candidates.Count < 2 &&
                    profile?.LastRecommendedProducts != null &&
                    profile.LastRecommendedProducts.Count >= 2)
                {
                    candidates.AddRange(profile.LastRecommendedProducts);
                }
            }

            var distinct = candidates
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(NormalizeProductCandidate)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            // 3. Logic Return thanh lịch của nhánh Voice
            return wantsCompareAll || distinct.Count > 2
                ? distinct
                : distinct.Take(2).ToList();
        }

        // CÁC HÀM HELPER XỊN TỪ NHÁNH VOICE (Giữ nguyên)
        private static List<string> ResolveRecommendationListReferences(string message, CustomerPreferenceProfile profile)
        {
            var recommendedProducts = ResolveActiveRecommendedProducts(profile);
            if (recommendedProducts.Count == 0)
                return new List<string>();

            var requestedIndexes = ResolveRequestedRecommendationIndexes(message, recommendedProducts.Count);
            if (requestedIndexes.Count == 0)
                return new List<string>();

            return requestedIndexes
                .Where(index => index >= 0 && index < recommendedProducts.Count)
                .Select(index => recommendedProducts[index])
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static List<string> ResolveActiveRecommendedProducts(CustomerPreferenceProfile profile)
        {
            if (profile?.CurrentRecommendedProducts != null && profile.CurrentRecommendedProducts.Count > 0)
                return profile.CurrentRecommendedProducts;

            if (profile?.LastRecommendedProducts != null && profile.LastRecommendedProducts.Count > 0)
                return profile.LastRecommendedProducts;

            if (profile?.BaseRecommendedProducts != null && profile.BaseRecommendedProducts.Count > 0)
                return profile.BaseRecommendedProducts;

            return new List<string>();
        }

        private static List<int> ResolveRequestedRecommendationIndexes(string message, int productCount)
        {
            var text = NormalizeText(message);
            var indexes = new List<int>();

            void Add(int oneBasedIndex)
            {
                var zeroBasedIndex = oneBasedIndex - 1;
                if (zeroBasedIndex >= 0 && zeroBasedIndex < productCount && !indexes.Contains(zeroBasedIndex))
                    indexes.Add(zeroBasedIndex);
            }

            if (text.Contains("dau tien"))
                Add(1);

            if (text.Contains("cuoi"))
                Add(productCount);

            foreach (Match match in Regex.Matches(text, @"\b(?:xe|mau|con)?\s*(?:thu|so)\s*(\d+)\b"))
            {
                if (int.TryParse(match.Groups[1].Value, out var oneBasedIndex))
                    Add(oneBasedIndex);
            }

            var wordIndexes = new Dictionary<string, int>
            {
                ["mot"] = 1,
                ["nhat"] = 1,
                ["hai"] = 2,
                ["nhi"] = 2,
                ["ba"] = 3,
                ["bon"] = 4,
                ["tu"] = 4,
                ["nam"] = 5
            };
            foreach (var (word, oneBasedIndex) in wordIndexes)
            {
                if (Regex.IsMatch(text, $@"\b(?:xe|mau|con)?\s*(?:thu|so)?\s*{word}\b"))
                    Add(oneBasedIndex);
            }

            return indexes;
        }
        
        private static CompareQuestionKind DetectCompareQuestionKind(string message, ParsedIntent intent)
        {
            var text = NormalizeText(message);

            bool isPriceQuestion =
     text.Contains("gia") ||
     text.Contains("bao nhieu") ||
     text.Contains("muc gia") ||
     text.Contains("re hon") ||
     text.Contains("mem hon") ||
     text.Contains("gia thap hon") ||
     text.Contains("xe nao re hon") ||
     text.Contains("mau nao re hon") ||
     text.Contains("con nao re hon");

            bool isFeatureQuestion =
                !string.IsNullOrWhiteSpace(intent?.ComparisonFeature) ||
                text.Contains("cop") ||
                text.Contains("chong chan") ||
                text.Contains("tiet kiem") ||
                text.Contains("em") ||
                text.Contains("dep") ||
                text.Contains("hop nu") ||
                text.Contains("uu nhuoc");

            if (isPriceQuestion)
                return CompareQuestionKind.Price;

            if (isFeatureQuestion)
                return CompareQuestionKind.Feature;

            return CompareQuestionKind.General;
        }

        private static string NormalizeText(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return string.Empty;

            var value = text.Trim().ToLowerInvariant();
            var map = new Dictionary<char, char>
            {
                ['à'] = 'a',
                ['á'] = 'a',
                ['ạ'] = 'a',
                ['ả'] = 'a',
                ['ã'] = 'a',
                ['â'] = 'a',
                ['ầ'] = 'a',
                ['ấ'] = 'a',
                ['ậ'] = 'a',
                ['ẩ'] = 'a',
                ['ẫ'] = 'a',
                ['ă'] = 'a',
                ['ằ'] = 'a',
                ['ắ'] = 'a',
                ['ặ'] = 'a',
                ['ẳ'] = 'a',
                ['ẵ'] = 'a',
                ['è'] = 'e',
                ['é'] = 'e',
                ['ẹ'] = 'e',
                ['ẻ'] = 'e',
                ['ẽ'] = 'e',
                ['ê'] = 'e',
                ['ề'] = 'e',
                ['ế'] = 'e',
                ['ệ'] = 'e',
                ['ể'] = 'e',
                ['ễ'] = 'e',
                ['ì'] = 'i',
                ['í'] = 'i',
                ['ị'] = 'i',
                ['ỉ'] = 'i',
                ['ĩ'] = 'i',
                ['ò'] = 'o',
                ['ó'] = 'o',
                ['ọ'] = 'o',
                ['ỏ'] = 'o',
                ['õ'] = 'o',
                ['ô'] = 'o',
                ['ồ'] = 'o',
                ['ố'] = 'o',
                ['ộ'] = 'o',
                ['ổ'] = 'o',
                ['ỗ'] = 'o',
                ['ơ'] = 'o',
                ['ờ'] = 'o',
                ['ớ'] = 'o',
                ['ợ'] = 'o',
                ['ở'] = 'o',
                ['ỡ'] = 'o',
                ['ù'] = 'u',
                ['ú'] = 'u',
                ['ụ'] = 'u',
                ['ủ'] = 'u',
                ['ũ'] = 'u',
                ['ư'] = 'u',
                ['ừ'] = 'u',
                ['ứ'] = 'u',
                ['ự'] = 'u',
                ['ử'] = 'u',
                ['ữ'] = 'u',
                ['ỳ'] = 'y',
                ['ý'] = 'y',
                ['ỵ'] = 'y',
                ['ỷ'] = 'y',
                ['ỹ'] = 'y',
                ['đ'] = 'd'
            };

            var chars = value.Select(c => map.TryGetValue(c, out var mapped) ? mapped : c).ToArray();
            value = new string(chars);
            value = value.Replace("_", " ");
            value = System.Text.RegularExpressions.Regex.Replace(value, @"\s+", " ").Trim();
            return value;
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
                    dp[i, j] = Math.Min(Math.Min(dp[i - 1, j] + 1, dp[i, j - 1] + 1), dp[i - 1, j - 1] + cost);
                }
            }

            return dp[a.Length, b.Length];
        }

        private static string NormalizeProductCandidate(string rawName)
        {
            if (string.IsNullOrWhiteSpace(rawName))
                return rawName;

            var normalized = NormalizeText(rawName);
            if (ProductAliases.TryGetValue(normalized, out var exactAlias))
                return exactAlias;

            string? bestKey = null;
            int bestDistance = int.MaxValue;

            foreach (var key in ProductAliases.Keys)
            {
                var distance = LevenshteinDistance(normalized, key);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    bestKey = key;
                }
            }

            if (bestKey != null && bestDistance <= 2)
                return ProductAliases[bestKey];

            return rawName;
        }

        private static string ExtractCoreName(string name)
        {
            var text = NormalizeText(name);
            foreach (var brand in new[] { "honda", "yamaha", "suzuki", "piaggio", "sym" })
            {
                if (text.StartsWith(brand + " "))
                    return text.Substring(brand.Length).Trim();
            }
            return text;
        }

        private static string? ResolveComparisonFeature(ParsedIntent intent, string message)
        {
            var text = NormalizeText(message);
            var rawFeature = intent?.ComparisonFeature?.Trim().ToLowerInvariant();
            if (text.Contains("do de di") ||
    text.Contains("de di") ||
    text.Contains("de lai") ||
    text.Contains("de chay") ||
    text.Contains("de dieu khien") ||
    text.Contains("gon nhe") ||
    text.Contains("nhe hon"))
            {
                return "easy_control";
            }

            if (text.Contains("kieu dang") ||
                text.Contains("dang xe") ||
                text.Contains("thiet ke") ||
                text.Contains("dep hon") ||
                text.Contains("thanh lich") ||
                text.Contains("tre trung"))
            {
                return "design_fit";
            }
            if (text.Contains("dep hon") || text.Contains("thanh lich hon") || text.Contains("mem mai hon") || text.Contains("kieu dang"))
                return "design_fit";
            if (text.Contains("cop rong"))
                return "storage";
            if (text.Contains("de chong chan") || text.Contains("yen thap"))
                return "low_seat";
            if (text.Contains("tiet kiem xang"))
                return "fuel_saving";
            if (text.Contains("hop nu") || text.Contains("nu tinh hon"))
                return "female_fit";
            if (text.Contains("di lam"))
                return "work_fit";
            if (text.Contains("di hoc") || text.Contains("sinh vien"))
                return "school_fit";

            if (text.Contains("di pho") || text.Contains("do thi") || text.Contains("noi thanh"))
                return "city_fit";

            if (text.Contains("nen chon") ||
           text.Contains("nen mua") ||
           text.Contains("chon xe nao") ||
           text.Contains("chon mau nao") ||
           text.Contains("chon 1") ||
           text.Contains("chon mot") ||
           text.Contains("lay 1") ||
           text.Contains("lay mot") ||
           text.Contains("chot 1") ||
           text.Contains("chot mot") ||
           text.Contains("chon gi") ||
           text.Contains("chon giup"))
            {
                return "decide_best";
            }

            if (text.Contains("di xa") || text.Contains("duong dai") || text.Contains("phuot"))
                return "distance_fit";

            if (text.Contains("ben") || text.Contains("it hong") || text.Contains("de bao duong") || text.Contains("phu tung"))
                return "durability";

            if (text.Contains("dang mua") || text.Contains("gia tri") || text.Contains("kinh te") || text.Contains("hop tien"))
                return "value";

            if (text.Contains("di em") || text.Contains("ngoi em") || text.Contains("em ai") || text.Contains("thoai mai"))
                return "ride_comfort";
            if (text.Contains("boc") ||
    text.Contains("may khoe") ||
    text.Contains("manh hon") ||
    text.Contains("khoe hon") ||
    text.Contains("tang toc"))
            {
                return "power";
            }
            return rawFeature switch
            {
                "decide_best" => "decide_best",
                "decision" => "decide_best",
                "storage" => "storage",
                "large_storage" => "storage",
                "cop_rong" => "storage",
                "low_seat" => "low_seat",
                "easy_control" => "low_seat",
                "de_chong_chan" => "low_seat",
                "fuel_saving" => "fuel_saving",
                "tiet_kiem_xang" => "fuel_saving",
                "female_fit" => "female_fit",
                "hop_nu" => "female_fit",
                "nu_tinh" => "female_fit",
                "work_fit" => "work_fit",
                "di_lam" => "work_fit",
                "school_fit" => "school_fit",
                "di_hoc" => "school_fit",
                "sinh_vien" => "school_fit",
                "design_fit" => "design_fit",
                "style_fit" => "design_fit",
                "beauty" => "design_fit",
                "dep" => "design_fit",
                "thanh_lich" => "design_fit",
                "price" => "price",
                "gia" => "price",
                _ => null
            };
        }
        private sealed class CompareScoreResult
        {
            public ProductSummaryDto Product { get; set; } = default!;
            public double Score { get; set; }
            public List<string> Reasons { get; set; } = new();
        }
        private enum CompareQuestionKind
        {
            General = 0,
            Price = 1,
            Feature = 2
        }
        private static bool ShouldUseRagForCompare(string message)
        {
            var text = NormalizeText(message);

            return text.Contains("bao hanh") ||
                   text.Contains("bao duong") ||
                   text.Contains("tra gop") ||
                   text.Contains("giay to") ||
                   text.Contains("thu tuc") ||
                   text.Contains("chinh sach") ||
                   text.Contains("bao hiem") ||
                   text.Contains("giao hang") ||
                   text.Contains("dang ky") ||
                   text.Contains("bien so");
        }
        private static string BuildRagCompareQuery(
            ProductSummaryDto first,
            ProductSummaryDto second,
            ParsedIntent intent,
            CustomerPreferenceProfile profile,
            string normalizedMessage)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"So sánh {first.Ten} và {second.Ten}.");
            sb.AppendLine($"Câu hỏi hiện tại: {normalizedMessage}");

            if (!string.IsNullOrWhiteSpace(intent.ComparisonFeature))
                sb.AppendLine($"Tiêu chí so sánh chính: {intent.ComparisonFeature}");
            if (!string.IsNullOrWhiteSpace(profile.Target))
                sb.AppendLine($"Đối tượng: {profile.Target}");
            if (profile.ForWork) sb.AppendLine("Nhu cầu: đi làm");
            if (profile.ForSchool) sb.AppendLine("Nhu cầu: đi học");
            if (profile.NeedsLowSeat) sb.AppendLine("Ưu tiên: dễ chống chân");
            if (profile.WantsLargeStorage) sb.AppendLine("Ưu tiên: cốp rộng");
            if (profile.WantsFuelSaving) sb.AppendLine("Ưu tiên: tiết kiệm xăng");

            sb.AppendLine("Hãy nêu ngắn gọn mẫu nào hợp hơn theo từng trường hợp.");
            return sb.ToString().Trim();
        }

      private static string BuildCompareAllReply(
            List<ProductSummaryDto> products,
            string normalizedMessage,
            ParsedIntent intent,
            CustomerPreferenceProfile profile)
        {
            var lines = new List<string>();

            // Lời chào kết hợp
            lines.Add("Mình so sánh nhanh các mẫu bên trên để bạn dễ chọn và xem xét:");
            lines.Add("");

            // 1. GIỮ TÍNH NĂNG VOICE: Hiển thị bảng Markdown tổng quan ngay từ đầu
            lines.Add(BuildComparisonTable(products));
            lines.Add("");

            // 2. ƯU TIÊN HEAD: Xử lý logic phân nhóm xe
            var easyRide = products
                .Where(x => ContainsAny(x.Ten, "Vision", "Janus", "Latte", "Attila", "Shark", "Zip"))
                .ToList();

            var balanced = products
                .Where(x => ContainsAny(x.Ten, "Freego", "Lead", "Impulse", "Address"))
                .ToList();

            var strong = products
                .Where(x =>
                    ContainsAny(x.Ten, "Air Blade", "Winner", "Exciter", "Raider", "Vario", "PCX", "SH") &&
                    !ContainsAny(x.Ten, "Wave", "Sirius", "Jupiter", "Smash", "Axelo", "GD110", "Star SR", "Galaxy Sport")
                )
                .ToList();

            var basicManual = products
                .Where(x => ContainsAny(x.Ten, "Wave", "Sirius", "Jupiter", "Smash", "Axelo", "GD110", "Star SR", "Galaxy Sport"))
                .ToList();

            var groupedIds = new HashSet<int>();

            void AddGroup(IEnumerable<ProductSummaryDto> group)
            {
                foreach (var item in group)
                    groupedIds.Add(item.Id);
            }

            AddGroup(easyRide);
            AddGroup(balanced);
            AddGroup(strong);
            AddGroup(basicManual);

            var others = products
                .Where(x => !groupedIds.Contains(x.Id))
                .ToList();

            if (easyRide.Any())
                lines.Add($"- Nhóm **dễ đi, nhẹ, hợp đi phố**: {string.Join(", ", easyRide.Select(x => x.Ten))}.");

            if (balanced.Any())
                lines.Add($"- Nhóm **cân bằng, tiện dụng hằng ngày**: {string.Join(", ", balanced.Select(x => x.Ten))}.");

            if (strong.Any())
                lines.Add($"- Nhóm **đầm hơn, máy khỏe hơn**: {string.Join(", ", strong.Select(x => x.Ten))}.");

            if (basicManual.Any())
                lines.Add($"- Nhóm **xe số phổ thông, rẻ và dễ nuôi**: {string.Join(", ", basicManual.Select(x => x.Ten))}.");

            if (others.Any())
                lines.Add($"- Nhóm **trung tính / cần cân nhắc thêm**: {string.Join(", ", others.Select(x => x.Ten))}.");

            lines.Add("");
            lines.Add("Ưu nhược điểm nhanh từng mẫu:");

            // 3. SỬA VÒNG LẶP: Kết hợp hiển thị giá (HEAD) và ưu/nhược điểm (Voice)
            foreach (var p in products)
            {
                lines.Add($"- **{p.Ten}** ({p.Gia:N0} VNĐ): ưu điểm {BuildPros(p)}; nhược điểm {BuildCons(p)}.");
            }

            lines.Add("");
            
            // 4. Chốt sale
            lines.Add(BuildMultiChoiceSuggestion(products, intent, profile, normalizedMessage));

            return string.Join("\n", lines).Trim();
        }

        private static string BuildMultiChoiceSuggestion(
            IReadOnlyList<ProductSummaryDto> products,
            ParsedIntent intent,
            CustomerPreferenceProfile profile,
            string normalizedMessage)
        {

            var cheapest = products.OrderBy(x => x.Gia).FirstOrDefault();

            var bestDaily =
                products.FirstOrDefault(x => ContainsAny(x.Ten, "Vision")) ??
                products.FirstOrDefault(x => ContainsAny(x.Ten, "Freego")) ??
                products.FirstOrDefault(x => ContainsAny(x.Ten, "Latte")) ??
                cheapest;

            var strongest =
                products.FirstOrDefault(x => ContainsAny(x.Ten, "Air Blade")) ??
                products.FirstOrDefault(x => ContainsAny(x.Ten, "Winner", "Exciter", "Raider"));

            var lines = new List<string>();

            if (cheapest != null && bestDaily != null && cheapest.Id == bestDaily.Id)
            {
                lines.Add($"Nếu muốn **tiết kiệm và dễ dùng hằng ngày**, mình nghiêng về **{cheapest.Ten}**.");
            }
            else
            {
                if (cheapest != null)
                    lines.Add($"Nếu muốn **rẻ nhất**, bạn nên xem **{cheapest.Ten}**.");

                if (bestDaily != null)
                    lines.Add($"Nếu muốn **dễ đi, ổn định lâu dài**, mình nghiêng về **{bestDaily.Ten}**.");
            }

            if (strongest != null && bestDaily != null && strongest.Id != bestDaily.Id)
            {
                lines.Add($"Nếu muốn **xe khỏe và đầm hơn**, **{strongest.Ten}** sẽ hợp hơn.");
            }

            lines.Add("Nếu bạn nói thêm nhu cầu chính như đi làm, đi học, chở đồ hay chiều cao, mình có thể chốt giúp 1 mẫu phù hợp nhất.");

            return string.Join("\n", lines);

        }

        private static string BuildComparisonTable(IReadOnlyList<ProductSummaryDto> products)
        {
            if (products == null || !products.Any())
                return string.Empty;

            var lines = new List<string>();

            foreach (var p in products)
            {
                var name = p.Ten ?? string.Empty;
                string prosCons = "ưu điểm là có mức giá đáng cân nhắc; nhược điểm là cần đối chiếu thêm theo nhu cầu cụ thể.";

                if (ContainsAny(name, "Vision"))
                    prosCons = "ưu điểm là nhẹ, dễ điều khiển và hợp đi phố; nhược điểm là máy không mạnh, đi xa nhiều sẽ không đầm bằng các mẫu thiên về máy khỏe.";
                else if (ContainsAny(name, "Latte"))
                    prosCons = "ưu điểm là dáng thanh lịch, dễ điều khiển, hợp đi hằng ngày; nhược điểm là giá nhỉnh hơn một chút so với vài mẫu phổ thông.";
                else if (ContainsAny(name, "Freego"))
                    prosCons = "ưu điểm là cân bằng, tiện dụng, giá mềm hơn nhóm 40 triệu; nhược điểm là kiểu dáng không thanh lịch bằng Latte/Vision.";
                else if (ContainsAny(name, "Air Blade"))
                    prosCons = "ưu điểm là máy khỏe, đi đầm, hợp người thích cảm giác chắc xe; nhược điểm là giá cao hơn và thân xe không gọn bằng nhóm xe ga nhỏ.";
                else if (ContainsAny(name, "Impulse", "Address"))
                    prosCons = "ưu điểm là giá mềm, xe ga dễ dùng; nhược điểm là thương hiệu và độ phổ biến không mạnh bằng Honda/Yamaha.";
                else if (ContainsAny(name, "Attila", "Shark"))
                    prosCons = "ưu điểm là giá dễ tiếp cận, đi phố ổn; nhược điểm là thương hiệu không mạnh bằng Honda/Yamaha.";
                else if (ContainsAny(name, "Future"))
                    prosCons = "ưu điểm là bền, thực dụng, tiết kiệm; nhược điểm là không tiện bằng xe ga.";
                else if (ContainsAny(name, "Wave", "Sirius", "Jupiter", "Smash", "Axelo", "GD110", "Star SR", "Galaxy Sport"))
                    prosCons = "ưu điểm là giá mềm, dễ nuôi; nhược điểm là tiện ích và kiểu dáng không bằng xe ga.";
                else if (ContainsAny(name, "Winner", "Exciter", "Raider"))
                    prosCons = "ưu điểm là khỏe, thể thao; nhược điểm là không hợp nếu bạn ưu tiên xe nhẹ, dễ đi.";

                lines.Add($"- **{name}**: {prosCons}");
            }

            return string.Join("\n", lines);
        }

        private static string BuildHighlight(ProductSummaryDto product)
        {
            if (ContainsAny(product.Ten, "Wave", "Sirius", "Future"))
                return "bền, tiết kiệm, chi phí dùng thấp";
            if (ContainsAny(product.Ten, "Vision", "Janus", "Latte", "Zip", "Shark", "Attila"))
                return "gọn, dễ đi phố, dễ làm quen";
            if (ContainsAny(product.Ten, "Lead", "Grande"))
                return "tiện dụng, cốp rộng, hợp đi hằng ngày";
            if (ContainsAny(product.Ten, "Air Blade", "Freego", "PCX"))
                return "đầm xe, tiện ích tốt, hợp đi làm";
            if (ContainsAny(product.Ten, "Winner", "Exciter", "Raider"))
                return "thể thao, máy khỏe, hợp người thích cảm giác lái";
            if (ContainsAny(product.Ten, "SH", "Vespa", "Sprint", "Liberty"))
                return "thiết kế nổi bật, thiên về hình ảnh";
            return "cân bằng trong tầm giá";
        }

        private static string BuildPros(ProductSummaryDto product)
        {
            if (ContainsAny(product.Ten, "Wave", "Sirius"))
                return "giá mềm, bền, tiết kiệm xăng";
            if (ContainsAny(product.Ten, "Future"))
                return "thực dụng, đi làm ổn, chi phí dùng dễ chịu";
            if (ContainsAny(product.Ten, "Vision", "Janus", "Latte", "Zip", "Shark", "Attila"))
                return "dáng gọn, dễ điều khiển, hợp đi phố";
            if (ContainsAny(product.Ten, "Lead", "Grande"))
                return "cốp rộng, tiện đi làm và chở đồ";
            if (ContainsAny(product.Ten, "Air Blade", "Freego", "PCX"))
                return "đầm xe, tiện ích tốt, đi hằng ngày ổn";
            if (ContainsAny(product.Ten, "Winner", "Exciter", "Raider"))
                return "máy khỏe, dáng thể thao, chạy xa tốt hơn";
            if (ContainsAny(product.Ten, "SH", "Vespa", "Sprint", "Liberty"))
                return "kiểu dáng sang, giữ hình ảnh tốt";
            return "có mức giá và cấu hình đáng cân nhắc";
        }

        private static string BuildCons(ProductSummaryDto product)
        {
            if (ContainsAny(product.Ten, "Wave", "Sirius", "Future"))
                return "tiện ích và cốp không bằng xe ga";
            if (ContainsAny(product.Ten, "Vision", "Janus", "Latte", "Zip", "Shark", "Attila"))
                return "không mạnh bằng nhóm xe đầm/máy khỏe";
            if (ContainsAny(product.Ten, "Lead", "Grande"))
                return "thân xe lớn hơn, không gọn bằng Vision/Janus";
            if (ContainsAny(product.Ten, "Air Blade", "Freego", "PCX"))
                return "giá và thân xe nhỉnh hơn nhóm gọn nhẹ";
            if (ContainsAny(product.Ten, "Winner", "Exciter", "Raider"))
                return "không tiện bằng xe ga khi đi phố hoặc chở đồ";
            if (ContainsAny(product.Ten, "SH", "Vespa", "Sprint", "Liberty"))
                return "giá cao, chi phí sử dụng cần cân nhắc";
            return "cần chốt thêm theo nhu cầu như đi làm, tiết kiệm xăng hay cốp rộng";
        }

        private static string BuildShortProsCons(ProductSummaryDto product)
        {
            var name = product.Ten ?? string.Empty;

            if (ContainsAny(name, "Vision"))
                return "ưu điểm là nhẹ, dễ điều khiển và hợp đi phố; nhược điểm là máy không mạnh, đi xa nhiều sẽ không đầm bằng các mẫu thiên về máy khỏe.";

            if (ContainsAny(name, "Freego"))
                return "ưu điểm là giá mềm, cốp tiện và dùng hằng ngày khá thực dụng; nhược điểm là cảm giác xe không thiên về độ đầm và sức mạnh.";

            if (ContainsAny(name, "Air Blade"))
                return "ưu điểm là máy khỏe hơn, chạy đầm và hợp đi xa hơn; nhược điểm là giá cao hơn, xe to và nặng hơn nhóm gọn nhẹ.";

            if (ContainsAny(name, "Lead"))
                return "ưu điểm là cốp rộng, tiện chở đồ và đi làm; nhược điểm là thân xe khá to, không linh hoạt bằng các mẫu xe ga gọn nhẹ.";

            if (ContainsAny(name, "Latte", "Grande"))
                return "ưu điểm là dáng thanh lịch, dễ đi trong phố; nhược điểm là giá nhỉnh hơn vài mẫu phổ thông.";

            if (ContainsAny(name, "Janus", "Zip"))
                return "ưu điểm là nhỏ gọn, dễ xoay xở trong phố; nhược điểm là tiện ích và độ đầm xe ở mức vừa phải.";

            if (ContainsAny(name, "Attila", "Shark"))
                return "ưu điểm là giá dễ tiếp cận, dáng mềm và dễ đi; nhược điểm là thương hiệu không phổ biến bằng Honda/Yamaha.";

            if (ContainsAny(name, "Impulse"))
                return "ưu điểm là giá mềm, xe ga thực dụng; nhược điểm là độ phổ biến và nhận diện thương hiệu chưa mạnh.";

            if (ContainsAny(name, "Address"))
                return "ưu điểm là nhỏ gọn, tiết kiệm và dễ dùng; nhược điểm là tiện ích không nổi bật bằng nhóm xe ga phổ biến.";

            if (ContainsAny(name, "Future"))
                return "ưu điểm là bền, tiết kiệm xăng và hợp đi làm; nhược điểm là không tiện bằng xe ga vì không có cốp rộng.";

            if (ContainsAny(name, "Wave", "Smash"))
                return "ưu điểm là rẻ, bền và tiết kiệm; nhược điểm là thiết kế và tiện ích khá cơ bản.";

            if (ContainsAny(name, "Sirius", "Jupiter", "Axelo", "GD110", "Star SR", "Galaxy Sport"))
                return "ưu điểm là xe số tiết kiệm, dễ bảo dưỡng; nhược điểm là tiện ích không bằng nhóm xe ga.";

            if (ContainsAny(name, "Winner", "Exciter", "Raider"))
                return "ưu điểm là máy khỏe, dáng thể thao; nhược điểm là không hợp nếu ưu tiên xe nhẹ, dễ đi hoặc nữ tính.";

            if (ContainsAny(name, "SH", "PCX", "Vario"))
                return "ưu điểm là đầm xe, hiện đại và có cảm giác cao cấp hơn; nhược điểm là giá cao và xe khá to.";

            return "ưu điểm là có mức giá đáng cân nhắc; nhược điểm là cần đối chiếu thêm theo nhu cầu cụ thể.";
        }
        private static List<string> BuildFeatureFocusedMiniComparison(
    ProductSummaryDto first,
    ProductSummaryDto second,
    string feature)
        {
            var lines = new List<string>();

            switch (feature)
            {
                case "work_fit":
                    lines.Add($"- **{first.Ten}**: {BuildWorkShortReason(first)}");
                    lines.Add($"- **{second.Ten}**: {BuildWorkShortReason(second)}");
                    break;

                case "school_fit":
                    lines.Add($"- **{first.Ten}**: {BuildSchoolShortReason(first)}");
                    lines.Add($"- **{second.Ten}**: {BuildSchoolShortReason(second)}");
                    break;

                case "power":
                    lines.Add($"- **{first.Ten}**: {BuildPowerShortReason(first)}");
                    lines.Add($"- **{second.Ten}**: {BuildPowerShortReason(second)}");
                    break;

                case "fuel_saving":
                    lines.Add($"- **{first.Ten}**: {BuildFuelShortReason(first)}");
                    lines.Add($"- **{second.Ten}**: {BuildFuelShortReason(second)}");
                    break;

                case "easy_control":
                case "low_seat":
                    lines.Add($"- **{first.Ten}**: {BuildEasyControlShortReason(first)}");
                    lines.Add($"- **{second.Ten}**: {BuildEasyControlShortReason(second)}");
                    break;

                case "female_fit":
                    lines.Add($"- **{first.Ten}**: {BuildFemaleShortReason(first)}");
                    lines.Add($"- **{second.Ten}**: {BuildFemaleShortReason(second)}");
                    break;

                default:
                    lines.Add($"- **{first.Ten}**: {BuildHighlight(first)}.");
                    lines.Add($"- **{second.Ten}**: {BuildHighlight(second)}.");
                    break;
            }

            return lines;
        }
        private static string BuildWorkShortReason(ProductSummaryDto product)
        {
            var name = product.Ten ?? string.Empty;

            if (ContainsAny(name, "Vision"))
                return "gọn, dễ đi phố, giá mềm hơn nên hợp đi làm hằng ngày trong nội thành.";
            if (ContainsAny(name, "Air Blade"))
                return "máy khỏe và chạy đầm hơn, hợp nếu đi làm xa hơn hoặc thích cảm giác chắc xe.";
            if (ContainsAny(name, "Future", "Wave", "Sirius"))
                return "bền, tiết kiệm và chi phí dùng thấp, hợp đi làm đều đặn.";
            if (ContainsAny(name, "Freego", "Lead"))
                return "tiện dụng, cốp ổn và hợp nhu cầu đi làm hằng ngày.";
            if (ContainsAny(name, "Winner", "Exciter", "Raider"))
                return "máy khỏe nhưng không tiện bằng xe ga/xe số phổ thông khi đi làm trong phố.";

            return "dùng đi làm được, nhưng nên cân nhắc thêm độ tiện dụng, chi phí và quãng đường.";
        }

        private static string BuildSchoolShortReason(ProductSummaryDto product)
        {
            var name = product.Ten ?? string.Empty;

            if (ContainsAny(name, "Vision", "Janus", "Zip"))
                return "nhỏ gọn, dễ gửi xe, dễ chạy và khá hợp học sinh/sinh viên.";
            if (ContainsAny(name, "Wave", "Sirius"))
                return "giá mềm, tiết kiệm, chi phí nuôi thấp nên hợp đi học.";
            if (ContainsAny(name, "Air Blade", "Lead", "SH", "PCX"))
                return "dùng ổn nhưng giá và thân xe nhỉnh hơn, không phải lựa chọn tiết kiệm nhất cho đi học.";

            return "có thể dùng đi học, nhưng nên cân nhắc thêm giá và độ dễ điều khiển.";
        }

        private static string BuildPowerShortReason(ProductSummaryDto product)
        {
            var name = product.Ten ?? string.Empty;

            if (ContainsAny(name, "Air Blade", "Winner", "Exciter", "Raider", "PCX", "SH", "Vario"))
                return "thiên về máy khỏe, chạy đầm và cảm giác bốc hơn.";
            if (ContainsAny(name, "Vision", "Janus", "Latte", "Zip"))
                return "thiên về nhẹ, dễ đi hơn là máy khỏe.";
            if (ContainsAny(name, "Future", "Wave", "Sirius"))
                return "bền và tiết kiệm, nhưng không phải nhóm ưu tiên máy bốc.";

            return "cần thêm thông số động cơ thực tế để kết luận chính xác.";
        }

        private static string BuildFuelShortReason(ProductSummaryDto product)
        {
            var name = product.Ten ?? string.Empty;

            if (ContainsAny(name, "Vision", "Wave", "Future", "Sirius", "Janus"))
                return "thiên về tiết kiệm và chi phí vận hành dễ chịu.";
            if (ContainsAny(name, "Air Blade", "SH", "PCX", "Winner", "Exciter"))
                return "máy khỏe hơn nhưng thường không phải lựa chọn tiết kiệm nhất.";

            return "mức tiết kiệm cần kiểm tra thêm theo phiên bản và cách sử dụng.";
        }

        private static string BuildEasyControlShortReason(ProductSummaryDto product)
        {
            var name = product.Ten ?? string.Empty;

            if (ContainsAny(name, "Vision", "Janus", "Latte", "Zip", "Attila", "Shark"))
                return "dáng gọn, dễ điều khiển và dễ làm quen.";
            if (ContainsAny(name, "Air Blade", "Lead", "SH", "PCX"))
                return "chạy đầm hơn nhưng thân xe to hơn, không gọn bằng nhóm xe nhỏ.";
            if (ContainsAny(name, "Winner", "Exciter", "Raider"))
                return "thiên thể thao, cần quen xe hơn, không phải lựa chọn dễ nhất.";

            return "độ dễ đi nên kiểm tra thêm theo chiều cao và cảm giác ngồi.";
        }

        private static string BuildFemaleShortReason(ProductSummaryDto product)
        {
            var name = product.Ten ?? string.Empty;

            if (ContainsAny(name, "Vision", "Latte", "Grande", "Janus", "Zip", "Attila", "Shark"))
                return "dáng gọn, mềm và dễ hợp nhu cầu nữ hơn.";
            if (ContainsAny(name, "Air Blade", "Winner", "Exciter", "Raider"))
                return "cá tính và đầm hơn, nhưng không mềm/gọn bằng nhóm xe thiên nữ.";

            return "cần cân nhắc thêm kiểu dáng, chiều cao yên và cảm giác điều khiển.";
        }
        private static string BuildDeterministicCompareReply(
      ProductSummaryDto first,
      ProductSummaryDto second,
      ParsedIntent intent,
      CustomerPreferenceProfile profile,
      string normalizedMessage,
      string? ragContext,
      bool isFollowUpCompare,
      string? resolvedFeature)
        {

            var detectedFeature = resolvedFeature ?? DetectFeature(normalizedMessage);
            var lines = new List<string>();
            if (string.Equals(detectedFeature, "decide_best", StringComparison.OrdinalIgnoreCase))
            {
                return BuildConditionalPickOneReply(first, second);
            }
            if (!isFollowUpCompare)
            {
                lines.Add($"Mình so sánh nhanh **{first.Ten}** và **{second.Ten}** cho bạn:");
                lines.Add("");
            }

            bool shouldShowPriceLine =
                string.IsNullOrWhiteSpace(detectedFeature) ||
                string.Equals(detectedFeature, "price", StringComparison.OrdinalIgnoreCase) ||
                !isFollowUpCompare;

            if (shouldShowPriceLine)
            {
                if (first.Gia != second.Gia)
                {
                    var cheaper = first.Gia < second.Gia ? first : second;
                    lines.Add($"- Về giá: **{cheaper.Ten}** mềm hơn ({cheaper.Gia:N0} VNĐ).");
                }
                else
                {
                    lines.Add($"- Về giá: hai mẫu đang ngang nhau ({first.Gia:N0} VNĐ).");
                }
            }
            if (isFollowUpCompare && !string.IsNullOrWhiteSpace(detectedFeature))
            {
                lines.AddRange(BuildFeatureFocusedMiniComparison(first, second, detectedFeature));
            }
            else
            {
                lines.AddRange(BuildRealWorldComparison(first, second));
            }

            if (!string.IsNullOrWhiteSpace(detectedFeature))
            {
                lines.Add("");
                lines.Add(BuildFeatureVerdict(first, second, detectedFeature, isFollowUpCompare));
            }
            lines.Add("");
            lines.Add(BuildCompareScoreText(first, second, detectedFeature, intent, profile, normalizedMessage));
            return string.Join("\n", lines).Trim();
        }
        private static string BuildConditionalPickOneReply(ProductSummaryDto first, ProductSummaryDto second)
        {
            var cheaper = first.Gia <= second.Gia ? first : second;
            var moreExpensive = cheaper.Id == first.Id ? second : first;

            bool firstIsVision = ContainsAny(first.Ten, "Vision");
            bool secondIsVision = ContainsAny(second.Ten, "Vision");
            bool firstIsAirBlade = ContainsAny(first.Ten, "Air Blade");
            bool secondIsAirBlade = ContainsAny(second.Ten, "Air Blade");

            if ((firstIsVision && secondIsAirBlade) || (secondIsVision && firstIsAirBlade))
            {
                var vision = firstIsVision ? first : second;
                var airBlade = firstIsAirBlade ? first : second;

                return
                    $"Nếu phải chọn 1 mẫu ngay thì mình sẽ chọn **{vision.Ten}** nếu bạn ưu tiên **giá dễ chịu, xe gọn, dễ đi hằng ngày**.\n\n" +
                    $"Còn nếu bạn ưu tiên **máy khỏe hơn, chạy đầm hơn và đi xa ổn hơn**, thì **{airBlade.Ten}** đáng chọn hơn.\n\n" +
                    $"Với nhu cầu phổ thông/chưa nói tiêu chí cụ thể, mình nghiêng nhẹ về **{vision.Ten}** vì dễ dùng và chi phí dễ chịu hơn.";
            }

            return
                $"Nếu phải chọn 1 mẫu ngay thì mình cần biết bạn ưu tiên tiêu chí nào hơn.\n\n" +
                $"- Nếu ưu tiên **giá dễ chịu / tiết kiệm chi phí**, mình nghiêng về **{cheaper.Ten}** ({cheaper.Gia:N0} VNĐ).\n" +
                $"- Nếu ưu tiên **cảm giác xe tốt hơn / trang bị hơn**, có thể cân nhắc **{moreExpensive.Ten}**.\n\n" +
                $"Bạn có thể nói thêm: **ưu tiên rẻ**, **máy khỏe**, **hợp nữ**, **đi làm**, hoặc **tiết kiệm xăng** để mình chốt chính xác hơn.";
        }
        private static List<string> BuildRealWorldComparison(ProductSummaryDto a, ProductSummaryDto b)
        {
            return new List<string>
    {
        $"- **{a.Ten}**: {BuildShortProsCons(a)}",
        $"- **{b.Ten}**: {BuildShortProsCons(b)}"
    };
        }
        private static CompareScoreResult ScoreForCompare(
    ProductSummaryDto product,
    string? feature,
    ParsedIntent intent,
    CustomerPreferenceProfile profile,
    string message)
        {
            double score = 5.0;
            var reasons = new List<string>();
            var text = NormalizeText(message);

            bool wantsFemale = feature == "female_fit" ||
                               intent.PrefersFemaleStyle ||
                               profile.PrefersFemaleStyle ||
                               text.Contains("hop nu") ||
                               text.Contains("cho nu");

            bool wantsStorage = feature == "storage";
            bool wantsFuel = feature == "fuel_saving";
            bool wantsEasy = feature == "low_seat" || feature == "easy_control";
            bool wantsPower = feature == "power";
            bool wantsCity = feature == "city_fit";
            bool wantsWork = feature == "work_fit";
            bool wantsSchool = feature == "school_fit";
            bool wantsDistance = feature == "distance_fit";
            bool wantsDurability = feature == "durability";
            bool wantsValue = feature == "value";
            bool wantsDesign = feature == "design_fit";
            bool wantsComfort = feature == "ride_comfort";

            if (wantsFemale)
            {
                if (ContainsAny(product.Ten, "Vision", "Latte", "Grande", "Janus", "Zip", "Attila", "Shark"))
                {
                    score += 2.2;
                    reasons.Add("dáng xe gọn, dễ hợp nữ");
                }

                if (ContainsAny(product.Ten, "Winner", "Exciter", "Raider"))
                {
                    score -= 2.0;
                    reasons.Add("kiểu xe khá thể thao, không ưu tiên cho nữ phổ thông");
                }
            }

            if (wantsStorage)
            {
                if (ContainsAny(product.Ten, "Freego", "Lead", "Latte", "Grande", "Air Blade"))
                {
                    score += 2.0;
                    reasons.Add("tiện hơn nếu ưu tiên cốp rộng");
                }
                else
                {
                    score -= 0.8;
                    reasons.Add("không nổi bật về cốp");
                }
            }

            if (wantsFuel)
            {
                if (ContainsAny(product.Ten, "Vision", "Wave", "Future", "Sirius", "Janus"))
                {
                    score += 2.0;
                    reasons.Add("phù hợp nếu ưu tiên tiết kiệm xăng");
                }
            }

            if (wantsEasy)
            {
                if (ContainsAny(product.Ten, "Vision", "Janus", "Latte", "Zip", "Attila", "Shark"))
                {
                    score += 1.8;
                    reasons.Add("dễ điều khiển, dễ làm quen");
                }
            }

            if (wantsPower)
            {
                if (ContainsAny(product.Ten, "Air Blade", "Winner", "Exciter", "Raider", "PCX", "SH"))
                {
                    score += 2.0;
                    reasons.Add("máy khỏe và cảm giác đầm hơn");
                }
                else if (ContainsAny(product.Ten, "PCX", "SH"))
                    score += 1.5;
            }

            if (wantsCity)
            {
                if (ContainsAny(product.Ten, "Vision", "Janus", "Latte", "Zip", "Attila", "Shark", "Freego"))
                {
                    score += 1.6;
                    reasons.Add("gọn và hợp đi phố");
                }
            }
            if (wantsWork)
            {
                if (ContainsAny(product.Ten, "Vision", "Future", "Wave", "Sirius", "Freego", "Lead"))
                {
                    score += 1.8;
                    reasons.Add("phù hợp đi làm hằng ngày");
                }

                if (ContainsAny(product.Ten, "Vision", "Future", "Wave", "Sirius"))
                {
                    score += 0.7;
                    reasons.Add("chi phí dùng dễ chịu");
                }

                if (ContainsAny(product.Ten, "Air Blade", "Lead", "Freego"))
                {
                    score += 0.7;
                    reasons.Add("đầm và tiện dụng hơn khi đi làm");
                }

                if (ContainsAny(product.Ten, "Winner", "Exciter", "Raider"))
                {
                    score -= 0.8;
                    reasons.Add("không tiện bằng xe phổ thông khi đi làm trong phố");
                }
            }

            if (wantsSchool)
            {
                if (ContainsAny(product.Ten, "Vision", "Wave", "Sirius", "Janus", "Zip"))
                {
                    score += 2.0;
                    reasons.Add("dễ đi và hợp đi học");
                }

                if (product.Gia <= 35_000_000m)
                {
                    score += 0.8;
                    reasons.Add("giá dễ tiếp cận");
                }

                if (ContainsAny(product.Ten, "Air Blade", "Lead", "SH", "PCX"))
                {
                    score -= 0.5;
                    reasons.Add("giá và thân xe nhỉnh hơn nhóm đi học phổ thông");
                }
            }
            if (wantsDistance)
            {
                if (ContainsAny(product.Ten, "Air Blade", "Winner", "Exciter", "PCX", "SH"))
                {
                    score += 2.2;
                    reasons.Add("máy khỏe và cảm giác xe đầm hơn khi đi xa");
                }
                else if (ContainsAny(product.Ten, "Future", "Freego"))
                {
                    score += 1.2;
                    reasons.Add("vẫn dùng ổn nếu thỉnh thoảng đi xa");
                }
            }

            if (wantsDurability)
            {
                if (ContainsAny(product.Ten, "Honda"))
                {
                    score += 1.8;
                    reasons.Add("lợi thế về độ phổ biến và dùng lâu dài");
                }
            }
            if (wantsDesign)
            {
                if (ContainsAny(product.Ten, "Latte", "Grande", "Janus", "Zip", "Attila", "Vespa", "Liberty"))
                {
                    score += 2.4;
                    reasons.Add("kiểu dáng mềm và thanh lịch hơn");
                }
                else if (ContainsAny(product.Ten, "Vision", "Freego", "Air Blade"))
                {
                    score += 1.8;
                    reasons.Add("kiểu dáng xe ga gọn, dễ hợp nhiều người");
                }
                else if (ContainsAny(product.Ten, "Jupiter", "Wave", "Sirius", "Future"))
                {
                    score += 0.8;
                    reasons.Add("thiên về thực dụng hơn là nổi bật kiểu dáng");
                }

                if (ContainsAny(product.Ten, "Winner", "Exciter", "Raider"))
                {
                    score += 1.4;
                    reasons.Add("dáng thể thao, cá tính hơn");
                }
            }

            if (wantsComfort)
            {
                if (ContainsAny(product.Ten, "Air Blade", "Freego", "Lead", "Latte", "Grande", "PCX", "SH"))
                {
                    score += 1.8;
                    reasons.Add("cảm giác ngồi và đi hằng ngày thoải mái hơn");
                }

                if (ContainsAny(product.Ten, "Winner", "Exciter", "Raider"))
                {
                    score -= 0.8;
                    reasons.Add("thiên thể thao hơn là êm ái");
                }
            }
            if (wantsValue)
            {
                if (product.Gia <= 35_000_000m)
                {
                    score += 1.4;
                    reasons.Add("giá dễ cân nhắc trong tầm tiền");
                }
            }

            if (!wantsDistance && product.Gia <= 35_000_000m)
            {
                score += 0.4;
                reasons.Add("giá khá dễ tiếp cận");
            }

            score = Math.Clamp(score, 1.0, 10.0);

            return new CompareScoreResult
            {
                Product = product,
                Score = Math.Round(score, 1),
                Reasons = reasons.Distinct().Take(2).ToList()
            };
        }
        private static string ToFitLevel(double score)
        {
            if (score >= 8.0)
                return "Rất phù hợp";

            if (score >= 6.8)
                return "Phù hợp cao";

            if (score >= 5.5)
                return "Khá phù hợp";

            if (score >= 4.0)
                return "Có thể cân nhắc";

            return "Ít phù hợp";
        }

        private static string BuildFitLevelLine(CompareScoreResult item)
        {
            var level = ToFitLevel(item.Score);

            return $"- **{item.Product.Ten}**: {level}" +
                   (item.Reasons.Any() ? $" - {string.Join(", ", item.Reasons)}." : ".");
        }
        private static string BuildCompareScoreText(
    ProductSummaryDto first,
    ProductSummaryDto second,
    string? feature,
    ParsedIntent intent,
    CustomerPreferenceProfile profile,
    string message)
        {
            var effectiveFeature = feature ?? profile.LastComparisonFeature;

            var s1 = ScoreForCompare(first, effectiveFeature, intent, profile, message);
            var s2 = ScoreForCompare(second, effectiveFeature, intent, profile, message);

            var winner = PickWinnerByFeatureScore(s1, s2, effectiveFeature);

            var lines = new List<string>
{
    "Mức độ phù hợp theo tiêu chí hiện tại:",
    BuildFitLevelLine(s1),
    BuildFitLevelLine(s2),
    $"→ Mình nghiêng về **{winner.Product.Ten}** hơn theo tiêu chí này."
};

            return string.Join("\n", lines);
        }

        private static string BuildFinalSuggestion(
     ProductSummaryDto a,
     ProductSummaryDto b,
     ParsedIntent intent,
     CustomerPreferenceProfile profile,
     string normalizedMessage)
        {
            var text = NormalizeText(normalizedMessage);

            bool wantsFemale =
                intent.PrefersFemaleStyle ||
                profile.PrefersFemaleStyle ||
                ContainsAny(text, "cho nu", "xe nu", "hop nu", "nu tinh");

            bool wantsMale =
                intent.PrefersMaleStyle ||
                profile.PrefersMaleStyle ||
                ContainsAny(text, "cho nam", "xe nam", "hop nam", "nam tinh");

            bool forWork =
                intent.ForWork || profile.ForWork || ContainsAny(text, "di lam", "di pho");

            bool forSchool =
                intent.ForSchool || profile.ForSchool || ContainsAny(text, "di hoc", "sinh vien", "hoc sinh");

            bool wantsFuelSaving =
                intent.WantsFuelSaving || profile.WantsFuelSaving || ContainsAny(text, "tiet kiem xang", "it hao xang");

            bool wantsEasy =
                intent.WantsEasyControl || profile.WantsEasyControl || profile.NeedsLowSeat ||
                ContainsAny(text, "de di", "de chong chan", "yen thap", "thap nguoi");

            bool wantsStorage =
                intent.WantsLargeStorage || profile.WantsLargeStorage || ContainsAny(text, "cop rong", "dung do", "nhieu do");

            var feature = ResolveComparisonFeature(intent, normalizedMessage)
                          ?? InferFeatureFromMessageOnly(normalizedMessage);
            var shouldCloseWithChoice = ShouldCloseWithChoice(normalizedMessage, intent, feature);

            if (!shouldCloseWithChoice)
            {
                return "Nếu muốn mình chọn ra mẫu phù hợp hơn, bạn nói thêm tiêu chí ưu tiên như giá mềm, cốp rộng, tiết kiệm xăng, dễ chống chân hoặc đi làm hằng ngày.";
            }

            if (!string.IsNullOrWhiteSpace(feature) &&
                !string.Equals(feature, "decide_best", StringComparison.OrdinalIgnoreCase))
            {
                var preferredByFeature = PickBestByComparisonFeature(new[] { a, b }, feature);
                return $"Chốt lại: nếu ưu tiên **{GetComparisonFeatureLabel(feature)}**, mình sẽ chọn **{preferredByFeature.Ten}** hơn, vì {BuildFeatureChoiceReason(preferredByFeature, feature)}.";
            }

            var preferred = PickBetterByProfile(a, b, wantsFemale, wantsMale, forWork, forSchool, wantsFuelSaving, wantsEasy, wantsStorage);

            if (wantsFemale)
                return $"Chốt lại: nếu chọn theo hướng **dễ đi và hợp nữ hơn**, mình nghiêng về **{preferred.Ten}**.";

            if (wantsMale)
                return $"Chốt lại: nếu chọn theo hướng **chắc xe và nam tính hơn**, mình nghiêng về **{preferred.Ten}**.";

            if (forWork)
                return $"Chốt lại: nếu dùng để **đi làm hằng ngày**, mình nghiêng về **{preferred.Ten}** vì dễ dùng và thực tế hơn.";

            if (forSchool)
                return $"Chốt lại: nếu dùng để **đi học / sinh viên**, mình nghiêng về **{preferred.Ten}** vì dễ đi và chi phí dùng lâu dài dễ chịu hơn.";

            if (wantsFuelSaving)
                return $"Chốt lại: nếu ưu tiên **tiết kiệm xăng**, mình nghiêng về **{preferred.Ten}**.";

            if (wantsEasy)
                return $"Chốt lại: nếu ưu tiên **dễ điều khiển / dễ chống chân**, mình nghiêng về **{preferred.Ten}**.";

            if (wantsStorage)
                return $"Chốt lại: nếu ưu tiên **cốp rộng và tiện mang đồ**, mình nghiêng về **{preferred.Ten}**.";

            var cheaper = a.Gia <= b.Gia ? a : b;
            var higher = a.Gia <= b.Gia ? b : a;

            return $"Chốt lại: nếu bạn cần **tiết kiệm và dễ đi hằng ngày** thì nên chọn **{cheaper.Ten}**.\n" +
                   $"Nếu bạn muốn **xe khỏe và đầm hơn** thì **{higher.Ten}** sẽ hợp hơn.";
        }

        private static bool ShouldCloseWithChoice(string normalizedMessage, ParsedIntent intent, string? feature)
        {
            var text = NormalizeText(normalizedMessage);

            if (!string.IsNullOrWhiteSpace(feature))
                return true;

            if (intent.WantsLargeStorage ||
                intent.WantsFuelSaving ||
                intent.WantsEasyControl ||
                intent.NeedsLowSeat ||
                intent.ForWork ||
                intent.ForSchool ||
                intent.PrefersFemaleStyle ||
                intent.PrefersMaleStyle)
            {
                return true;
            }

            return ContainsAny(
                text,
                "nen chon",
                "nen mua",
                "chon xe nao",
                "chon mau nao",
                "xe nao nen chon",
                "mau nao nen chon",
                "cai nao",
                "xe nao",
                "mau nao",
                "con nao",
                "tot hon",
                "on hon",
                "hop hon",
                "nhinh hon");
        }

        private static ProductSummaryDto PickBestByComparisonFeature(
            IEnumerable<ProductSummaryDto> products,
            string feature)
        {
            return products
                .OrderByDescending(x => ScoreProductForComparisonFeature(x, feature))
                .ThenBy(x => x.Gia > 0 ? x.Gia : decimal.MaxValue)
                .First();
        }

        private static int ScoreProductForComparisonFeature(ProductSummaryDto product, string feature)
        {
            var name = product.Ten ?? string.Empty;
            var category = NormalizeText(product.Loai ?? string.Empty);
            var normalizedFeature = NormalizeText(feature);

            return normalizedFeature switch
            {
                "storage" => ScoreStorage(product, name, category),
                "fuel saving" => ScoreFuelSaving(product, name),
                "low seat" => ScoreLowSeat(product, name),
                "female fit" => ScoreFemaleFit(product, name, category),
                "work fit" => ScoreWorkFit(product, name),
                "school fit" => ScoreSchoolFit(product, name),
                "design fit" => ScoreDesignFit(product, name),
                _ => ScoreGeneral(product, name)
            };
        }

        private static int ScoreStorage(ProductSummaryDto product, string name, string category)
        {
            var score = 0;
            if (ContainsAny(name, "Lead", "Freego", "Grande")) score += 40;
            if (ContainsAny(name, "Air Blade", "Latte", "Address", "PCX")) score += 30;
            if (category.Contains("ga")) score += 8;
            if (product.Gia <= 45_000_000m) score += 4;
            return score;
        }

        private static int ScoreFuelSaving(ProductSummaryDto product, string name)
        {
            var score = 0;
            if (ContainsAny(name, "Wave", "Sirius", "Future", "Vision", "Janus")) score += 36;
            if (product.Gia <= 40_000_000m) score += 6;
            return score;
        }

        private static int ScoreLowSeat(ProductSummaryDto product, string name)
        {
            var score = 0;
            if (ContainsAny(name, "Vision", "Janus", "Latte", "Zip", "Attila", "Shark")) score += 36;
            if (ContainsAny(name, "Winner", "Exciter", "SH", "PCX")) score -= 14;
            if (product.Gia <= 40_000_000m) score += 4;
            return score;
        }

        private static int ScoreFemaleFit(ProductSummaryDto product, string name, string category)
        {
            var score = 0;
            if (ContainsAny(name, "Vision", "Latte", "Grande", "Janus", "Zip", "Attila", "Shark")) score += 36;
            if (ContainsAny(name, "Winner", "Exciter", "Raider")) score -= 30;
            if (category.Contains("ga")) score += 8;
            if (product.Gia <= 45_000_000m) score += 4;
            return score;
        }

        private static int ScoreWorkFit(ProductSummaryDto product, string name)
        {
            var score = 0;
            if (ContainsAny(name, "Air Blade", "Freego", "Future", "Vision", "Lead", "Wave")) score += 34;
            if (ContainsAny(name, "SH", "PCX")) score -= 8;
            if (product.Gia <= 50_000_000m) score += 5;
            return score;
        }

        private static int ScoreSchoolFit(ProductSummaryDto product, string name)
        {
            var score = 0;
            if (ContainsAny(name, "Vision", "Wave", "Sirius", "Janus", "Zip")) score += 36;
            if (product.Gia <= 35_000_000m) score += 12;
            if (product.Gia >= 50_000_000m) score -= 18;
            return score;
        }

        private static int ScoreDesignFit(ProductSummaryDto product, string name)
        {
            var score = 0;
            if (ContainsAny(name, "Latte", "Grande", "Janus", "Zip", "Attila", "Vespa", "Liberty")) score += 34;
            if (ContainsAny(name, "Vision", "Air Blade", "Freego")) score += 18;
            if (product.Gia <= 50_000_000m) score += 3;
            return score;
        }

        private static int ScoreGeneral(ProductSummaryDto product, string name)
        {
            var score = 0;
            if (ContainsAny(name, "Vision", "Janus", "Wave", "Sirius", "Future", "Air Blade", "Freego", "Lead")) score += 20;
            if (product.Gia <= 45_000_000m) score += 8;
            return score;
        }

        private static string GetComparisonFeatureLabel(string feature)
        {
            return NormalizeText(feature) switch
            {
                "storage" => "cốp rộng / tiện mang đồ",
                "fuel saving" => "tiết kiệm xăng",
                "low seat" => "dễ chống chân / dễ kiểm soát",
                "female fit" => "dễ đi và hợp nữ hơn",
                "work fit" => "đi làm hằng ngày",
                "school fit" => "đi học / sinh viên",
                "design fit" => "kiểu dáng / độ thanh lịch",
                _ => "nhu cầu sử dụng tổng thể"
            };
        }

        private static string BuildFeatureChoiceReason(ProductSummaryDto product, string feature)
        {
            return NormalizeText(feature) switch
            {
                "storage" => "mẫu này nổi bật hơn về tính tiện dụng và khả năng mang đồ",
                "fuel saving" => "mẫu này thiên về chi phí sử dụng dễ chịu và đi hằng ngày kinh tế hơn",
                "low seat" => "mẫu này gọn và dễ kiểm soát hơn khi đi phố hoặc dừng đèn đỏ",
                "female fit" => "mẫu này có dáng dễ làm quen và hợp nhu cầu di chuyển nhẹ nhàng hơn",
                "work fit" => "mẫu này cân bằng hơn giữa độ thực dụng, tiện ích và chi phí dùng hằng ngày",
                "school fit" => "mẫu này dễ đi và chi phí sở hữu dễ chịu hơn",
                "design fit" => "mẫu này có lợi thế hơn về cảm giác thanh lịch và dễ hợp gu",
                _ => $"mẫu này cân bằng hơn trong nhóm đang so sánh"
            };
        }
        private static ProductSummaryDto PickBetterByProfile(
    ProductSummaryDto a,
    ProductSummaryDto b,
    bool wantsFemale,
    bool wantsMale,
    bool forWork,
    bool forSchool,
    bool wantsFuelSaving,
    bool wantsEasy,
    bool wantsStorage)
        {
            var scoreA = ScoreProductForProfile(a, wantsFemale, wantsMale, forWork, forSchool, wantsFuelSaving, wantsEasy, wantsStorage);
            var scoreB = ScoreProductForProfile(b, wantsFemale, wantsMale, forWork, forSchool, wantsFuelSaving, wantsEasy, wantsStorage);

            if (scoreA == scoreB)
                return a.Gia <= b.Gia ? a : b;

            return scoreA > scoreB ? a : b;
        }

        private static ProductSummaryDto PickBestByProfile(
            IReadOnlyList<ProductSummaryDto> products,
            ParsedIntent intent,
            CustomerPreferenceProfile profile,
            string normalizedText)
        {
            bool wantsFemale =
                intent.PrefersFemaleStyle ||
                profile.PrefersFemaleStyle ||
                ContainsAny(normalizedText, "cho nu", "xe nu", "hop nu", "nu tinh");

            bool wantsMale =
                intent.PrefersMaleStyle ||
                profile.PrefersMaleStyle ||
                ContainsAny(normalizedText, "cho nam", "xe nam", "hop nam", "nam tinh");

            bool forWork =
                intent.ForWork || profile.ForWork || ContainsAny(normalizedText, "di lam", "di pho");

            bool forSchool =
                intent.ForSchool || profile.ForSchool || ContainsAny(normalizedText, "di hoc", "sinh vien", "hoc sinh");

            bool wantsFuelSaving =
                intent.WantsFuelSaving || profile.WantsFuelSaving || ContainsAny(normalizedText, "tiet kiem xang", "it hao xang");

            bool wantsEasy =
                intent.WantsEasyControl || profile.WantsEasyControl || profile.NeedsLowSeat ||
                ContainsAny(normalizedText, "de di", "de chong chan", "yen thap", "thap nguoi");

            bool wantsStorage =
                intent.WantsLargeStorage || profile.WantsLargeStorage || ContainsAny(normalizedText, "cop rong", "dung do", "nhieu do");

            return products
                .OrderByDescending(x => ScoreProductForProfile(x, wantsFemale, wantsMale, forWork, forSchool, wantsFuelSaving, wantsEasy, wantsStorage))
                .ThenBy(x => x.Gia > 0 ? x.Gia : decimal.MaxValue)
                .First();
        }
        private static int ScoreProductForProfile(
    ProductSummaryDto p,
    bool wantsFemale,
    bool wantsMale,
    bool forWork,
    bool forSchool,
    bool wantsFuelSaving,
    bool wantsEasy,
    bool wantsStorage)
        {
            var name = p.Ten ?? string.Empty;
            var category = NormalizeText(p.Loai ?? string.Empty);

            int score = 0;

            if (wantsFemale)
            {
                if (ContainsAny(name, "Vision", "Latte", "Grande", "Janus", "Zip", "Attila", "Shark")) score += 35;
                if (ContainsAny(name, "Winner", "Exciter", "Raider", "Sonic", "CBR", "Rebel")) score -= 40;
                if (category.Contains("ga")) score += 12;
            }

            if (wantsMale)
            {
                if (ContainsAny(name, "Air Blade", "Winner", "Future", "Exciter", "PCX", "SH")) score += 28;
                if (ContainsAny(name, "Latte", "Grande", "Zip")) score -= 10;
            }

            if (forWork)
            {
                if (ContainsAny(name, "Air Blade", "Vision", "Future", "Freego", "Lead", "Wave")) score += 28;
                if (ContainsAny(name, "SH", "PCX", "CBR", "Rebel")) score -= 12;
            }

            if (forSchool)
            {
                if (ContainsAny(name, "Vision", "Wave", "Sirius", "Janus", "Zip")) score += 30;
                if (p.Gia <= 35_000_000m) score += 12;
                if (p.Gia >= 50_000_000m) score -= 20;
            }

            if (wantsFuelSaving)
            {
                if (ContainsAny(name, "Vision", "Wave", "Sirius", "Future", "Janus")) score += 28;
            }

            if (wantsEasy)
            {
                if (ContainsAny(name, "Vision", "Janus", "Latte", "Zip", "Attila", "Shark")) score += 30;
                if (ContainsAny(name, "Winner", "Exciter", "Raider", "SH", "PCX")) score -= 16;
            }

            if (wantsStorage)
            {
                if (ContainsAny(name, "Lead", "Freego", "Air Blade", "Latte", "Grande")) score += 26;
                if (category.Contains("ga")) score += 8;
            }

            if (p.Gia <= 35_000_000m)
                score += 6;

            return score;
        }
        private static string? InferFeatureFromMessageOnly(string message)
        {
            var text = NormalizeText(message);

            if (text.Contains("tiet kiem hon") ||
     text.Contains("tiet kiem xang") ||
     text.Contains("it hao xang") ||
     text.Contains("an xang it") ||
     text.Contains("do hao xang"))
                return "fuel_saving";

            if (text.Contains("re hon") ||
                text.Contains("gia mem hon") ||
                text.Contains("it tien hon"))
                return "price";

            if (text.Contains("dep") || text.Contains("thanh lich") || text.Contains("mem mai"))
                return "design_fit";

            return null;
        }

        private static string BuildPriceCompareReply(ProductSummaryDto first, ProductSummaryDto second)
        {
            var lines = new List<string>
            {
                $"Mình so sánh nhanh giá **{first.Ten}** và **{second.Ten}**:",
                "",
                BuildComparisonTable(new[] { first, second }),
                ""
            };

            if (first.Gia == second.Gia)
            {
                lines.Add($"Về **giá** thì hai mẫu đang ngang nhau, cùng ở mức {first.Gia:N0} VNĐ.");
                lines.Add($"Chốt lại: nếu chỉ xét **giá**, hai mẫu ngang nhau; nên ưu tiên mẫu hợp hơn với nhu cầu sử dụng thực tế.");
                return string.Join("\n", lines).Trim();
            }

            var cheaper = first.Gia < second.Gia ? first : second;
            var higher = first.Gia < second.Gia ? second : first;
            lines.Add($"Nếu xét riêng về **giá** thì **{cheaper.Ten}** mềm hơn với mức {cheaper.Gia:N0} VNĐ; còn **{higher.Ten}** đang ở mức {higher.Gia:N0} VNĐ.");
            lines.Add($"Chốt lại: nếu tiêu chí chính là **giá mềm**, nên ưu tiên **{cheaper.Ten}** hơn.");
            return string.Join("\n", lines).Trim();
        }
        private static string BuildFeatureVerdict(
        ProductSummaryDto first,
        ProductSummaryDto second,
        string feature,
        bool isFollowUpCompare)
        {
            if (string.IsNullOrWhiteSpace(feature))
                return BuildGeneralVerdict(first, second, isFollowUpCompare);

            var s1 = ScoreForCompare(first, feature, new ParsedIntent(), new CustomerPreferenceProfile(), string.Empty);
            var s2 = ScoreForCompare(second, feature, new ParsedIntent(), new CustomerPreferenceProfile(), string.Empty);

            var winner = PickWinnerByFeatureScore(s1, s2, feature);

            return feature switch
            {
                "storage" =>
                    $"Nếu xét riêng về **cốp rộng / tiện mang đồ** thì mình nghiêng về **{winner.Product.Ten}** hơn.",

                "fuel_saving" =>
                    $"Nếu xét riêng về **tiết kiệm xăng / chi phí vận hành** thì mình nghiêng về **{winner.Product.Ten}** hơn.",

                "female_fit" =>
                    $"Nếu xét theo hướng **hợp nữ / dễ đi** thì mình nghiêng về **{winner.Product.Ten}** hơn.",

                "low_seat" or "easy_control" =>
                    $"Nếu ưu tiên **dễ chống chân / dễ kiểm soát** thì mình nghiêng về **{winner.Product.Ten}** hơn.",

                "design_fit" =>
                    $"Nếu xét riêng về **kiểu dáng / độ hợp gu** thì mình nghiêng về **{winner.Product.Ten}** hơn.",

                "work_fit" =>
                    $"Nếu dùng để **đi làm hằng ngày**, mình nghiêng về **{winner.Product.Ten}** hơn.",

                "school_fit" =>
                    $"Nếu dùng để **đi học / sinh viên**, mình nghiêng về **{winner.Product.Ten}** hơn.",

                "power" =>
                    $"Nếu ưu tiên **máy khỏe / cảm giác bốc hơn** thì mình nghiêng về **{winner.Product.Ten}** hơn.",

                "city_fit" =>
                    $"Nếu chủ yếu **đi phố**, mình nghiêng về **{winner.Product.Ten}** hơn.",

                "distance_fit" =>
                    $"Nếu hay **đi xa / đi đường dài**, mình nghiêng về **{winner.Product.Ten}** hơn.",

                "durability" =>
                    $"Nếu ưu tiên **độ bền / dễ dùng lâu dài**, mình nghiêng về **{winner.Product.Ten}** hơn.",

                "value" =>
                    $"Nếu xét **đáng mua trong tầm giá**, mình nghiêng về **{winner.Product.Ten}** hơn.",

                _ =>
                    $"Nếu xét theo tiêu chí này, mình nghiêng về **{winner.Product.Ten}** hơn."
            };
        }
        private static CompareScoreResult PickWinnerByFeatureScore(
    CompareScoreResult first,
    CompareScoreResult second,
    string? feature)
        {
            if (first.Score > second.Score)
                return first;

            if (second.Score > first.Score)
                return second;

            // Tie-break theo từng tiêu chí để tránh kết luận bị ngược nhau
            var f1 = NormalizeText(feature ?? string.Empty);
            var n1 = first.Product.Ten ?? string.Empty;
            var n2 = second.Product.Ten ?? string.Empty;

            if (f1 == "design_fit")
            {
                var s1 = ScoreDesignCandidate(first.Product);
                var s2 = ScoreDesignCandidate(second.Product);
                if (s1 != s2)
                    return s1 > s2 ? first : second;
            }

            if (f1 == "fuel_saving")
            {
                var s1 = ScoreFuelCandidate(first.Product);
                var s2 = ScoreFuelCandidate(second.Product);
                if (s1 != s2)
                    return s1 > s2 ? first : second;
            }

            if (f1 is "low_seat" or "easy_control" or "female_fit")
            {
                var s1 = ScoreEasyCandidate(first.Product);
                var s2 = ScoreEasyCandidate(second.Product);
                if (s1 != s2)
                    return s1 > s2 ? first : second;
            }

            // Tie cuối cùng: nếu điểm bằng nhau thì chọn xe rẻ hơn
            if (first.Product.Gia != second.Product.Gia)
                return first.Product.Gia < second.Product.Gia ? first : second;

            return first;
        }
        private static int ScoreDesignCandidate(ProductSummaryDto product)
        {
            var name = product.Ten ?? string.Empty;
            var score = 0;

            if (ContainsAny(name, "Latte", "Grande", "Janus", "Zip", "Attila", "Vespa", "Liberty"))
                score += 40;
            if (ContainsAny(name, "Vision", "Freego", "Air Blade"))
                score += 30;

            if (ContainsAny(name, "Jupiter", "Wave", "Sirius", "Future"))
                score += 10;

            if (ContainsAny(name, "Winner", "Exciter", "Raider"))
                score += 18;

            return score;
        }

        private static int ScoreFuelCandidate(ProductSummaryDto product)
        {
            var name = product.Ten ?? string.Empty;
            var score = 0;

            if (ContainsAny(name, "Wave", "Sirius", "Jupiter", "Future"))
                score += 40;

            if (ContainsAny(name, "Vision", "Janus", "Address"))
                score += 32;

            if (ContainsAny(name, "Freego", "Latte", "Grande", "Attila", "Shark"))
                score += 22;

            if (ContainsAny(name, "Air Blade", "SH", "PCX", "Winner", "Exciter", "Raider"))
                score += 10;

            if (product.Gia <= 35_000_000m)
                score += 5;

            return score;
        }

        private static int ScoreEasyCandidate(ProductSummaryDto product)
        {
            var name = product.Ten ?? string.Empty;
            var score = 0;

            if (ContainsAny(name, "Vision", "Janus", "Latte", "Zip", "Attila", "Shark"))
                score += 40;

            if (ContainsAny(name, "Freego", "Lead", "Grande"))
                score += 25;

            if (ContainsAny(name, "Wave", "Sirius", "Jupiter", "Future"))
                score += 20;

            if (ContainsAny(name, "Winner", "Exciter", "Raider", "SH", "PCX"))
                score -= 10;

            return score;
        }
        private static string BuildStorageVerdict(ProductSummaryDto first, ProductSummaryDto second, bool isFollowUpCompare)
        {
            if (ContainsAny(first.Ten, "Freego", "Latte", "Lead", "Address", "Air Blade") &&
                !ContainsAny(second.Ten, "Freego", "Latte", "Lead", "Address", "Air Blade"))
            {
                return isFollowUpCompare
                    ? $"Nếu xét riêng về **cốp rộng** thì **{first.Ten}** nhỉnh hơn, nên tiện mang đồ hơn."
                    : $"Nếu bạn ưu tiên **cốp rộng / tiện mang đồ** thì mình nghiêng hơn về **{first.Ten}**.";
            }

            if (ContainsAny(second.Ten, "Freego", "Latte", "Lead", "Address", "Air Blade") &&
                !ContainsAny(first.Ten, "Freego", "Latte", "Lead", "Address", "Air Blade"))
            {
                return isFollowUpCompare
                    ? $"Nếu xét riêng về **cốp rộng** thì **{second.Ten}** nhỉnh hơn, nên tiện mang đồ hơn."
                    : $"Nếu bạn ưu tiên **cốp rộng / tiện mang đồ** thì mình nghiêng hơn về **{second.Ten}**.";
            }

            return isFollowUpCompare
                ? "Nếu xét riêng về **cốp rộng** thì mình sẽ nghiêng về mẫu thiên về xe ga hoặc tính tiện dụng hơn trong hai xe này."
                : "Nếu xét theo tiêu chí **cốp rộng** thì mình sẽ nghiêng về mẫu thiên về xe ga hoặc tính tiện dụng hơn trong hai xe này.";
        }

        private static string BuildFuelSavingVerdict(ProductSummaryDto first, ProductSummaryDto second, bool isFollowUpCompare)
        {
            if (ContainsAny(first.Ten, "Vision", "Wave", "Sirius", "Future") && !ContainsAny(second.Ten, "Vision", "Wave", "Sirius", "Future"))
                return isFollowUpCompare ? $"Nếu xét riêng về **tiết kiệm xăng** thì **{first.Ten}** nhỉnh hơn để cân nhắc." : $"Nếu bạn ưu tiên **tiết kiệm xăng** thì **{first.Ten}** nhỉnh hơn để cân nhắc.";
            if (ContainsAny(second.Ten, "Vision", "Wave", "Sirius", "Future") && !ContainsAny(first.Ten, "Vision", "Wave", "Sirius", "Future"))
                return isFollowUpCompare ? $"Nếu xét riêng về **tiết kiệm xăng** thì **{second.Ten}** nhỉnh hơn để cân nhắc." : $"Nếu bạn ưu tiên **tiết kiệm xăng** thì **{second.Ten}** nhỉnh hơn để cân nhắc.";
            return isFollowUpCompare ? "Nếu xét riêng về **tiết kiệm xăng** thì hai mẫu này khá gần nhau, nhưng mình sẽ nghiêng nhẹ về mẫu thực dụng hơn." : "Nếu xét riêng về **tiết kiệm xăng** thì hai mẫu này khá gần nhau, nhưng mình sẽ nghiêng nhẹ về mẫu thực dụng hơn.";
        }

        private static string BuildLowSeatVerdict(ProductSummaryDto first, ProductSummaryDto second, bool isFollowUpCompare)
        {
            if (ContainsAny(first.Ten, "Vision", "Janus", "Latte", "Zip") && !ContainsAny(second.Ten, "Vision", "Janus", "Latte", "Zip"))
                return isFollowUpCompare ? $"Nếu ưu tiên **dễ chống chân / dễ kiểm soát** thì **{first.Ten}** hợp hơn." : $"Nếu bạn ưu tiên **dễ chống chân / dễ kiểm soát** thì **{first.Ten}** hợp hơn.";
            if (ContainsAny(second.Ten, "Vision", "Janus", "Latte", "Zip") && !ContainsAny(first.Ten, "Vision", "Janus", "Latte", "Zip"))
                return isFollowUpCompare ? $"Nếu ưu tiên **dễ chống chân / dễ kiểm soát** thì **{second.Ten}** hợp hơn." : $"Nếu bạn ưu tiên **dễ chống chân / dễ kiểm soát** thì **{second.Ten}** hợp hơn.";
            return isFollowUpCompare ? "Nếu xét theo hướng **dễ chống chân** thì mình sẽ nghiêng về mẫu gọn và dễ làm quen hơn." : "Nếu xét theo hướng **dễ chống chân** thì mình sẽ nghiêng về mẫu gọn và dễ làm quen hơn.";
        }

        private static string BuildFemaleVerdict(ProductSummaryDto first, ProductSummaryDto second, bool isFollowUpCompare)
        {
            if (ContainsAny(first.Ten, "Latte", "Grande", "Janus", "Zip", "Vision") && !ContainsAny(second.Ten, "Latte", "Grande", "Janus", "Zip", "Vision"))
                return isFollowUpCompare ? $"Nếu xét theo hướng **hợp nữ / nữ tính hơn** thì **{first.Ten}** nhỉnh hơn." : $"Nếu xét theo hướng **hợp nữ / nữ tính hơn** thì mình nghiêng hơn về **{first.Ten}**.";
            if (ContainsAny(second.Ten, "Latte", "Grande", "Janus", "Zip", "Vision") && !ContainsAny(first.Ten, "Latte", "Grande", "Janus", "Zip", "Vision"))
                return isFollowUpCompare ? $"Nếu xét theo hướng **hợp nữ / nữ tính hơn** thì **{second.Ten}** nhỉnh hơn." : $"Nếu xét theo hướng **hợp nữ / nữ tính hơn** thì mình nghiêng hơn về **{second.Ten}**.";
            return isFollowUpCompare ? "Nếu chỉ chốt nhanh theo hướng **hợp nữ** thì mình nghiêng về mẫu có dáng mềm và dễ làm quen hơn." : "Nếu chỉ chốt nhanh theo hướng **hợp nữ** thì mình nghiêng hơn về mẫu có dáng mềm và dễ làm quen hơn trong hai xe này.";
        }

        private static string BuildDesignVerdict(ProductSummaryDto first, ProductSummaryDto second, bool isFollowUpCompare)
        {
            bool firstElegant = ContainsAny(first.Ten, "Latte", "Grande", "Zip", "Attila", "Janus");
            bool secondElegant = ContainsAny(second.Ten, "Latte", "Grande", "Zip", "Attila", "Janus");
            bool firstNeutralPractical = ContainsAny(first.Ten, "Vision", "Air Blade", "Future", "Freego");
            bool secondNeutralPractical = ContainsAny(second.Ten, "Vision", "Air Blade", "Future", "Freego");

            if (firstElegant && !secondElegant)
                return isFollowUpCompare ? $"Nếu xét riêng về **kiểu dáng / độ thanh lịch** thì mình nghiêng hơn về **{first.Ten}**." : $"Nếu xét riêng về **kiểu dáng / độ thanh lịch** thì mình nghiêng hơn về **{first.Ten}**, vì mẫu này thiên về dáng mềm và cảm giác thanh lịch hơn.";
            if (secondElegant && !firstElegant)
                return isFollowUpCompare ? $"Nếu xét riêng về **kiểu dáng / độ thanh lịch** thì mình nghiêng hơn về **{second.Ten}**." : $"Nếu xét riêng về **kiểu dáng / độ thanh lịch** thì mình nghiêng hơn về **{second.Ten}**, vì mẫu này thiên về dáng mềm và cảm giác thanh lịch hơn.";
            if (firstNeutralPractical && !secondNeutralPractical)
                return isFollowUpCompare ? $"Nếu xét theo hướng **đẹp kiểu gọn gàng, trung tính** thì **{first.Ten}** dễ hợp hơn." : $"Nếu xét theo hướng **đẹp kiểu gọn gàng, trung tính** thì **{first.Ten}** dễ hợp hơn.";
            if (secondNeutralPractical && !firstNeutralPractical)
                return isFollowUpCompare ? $"Nếu xét theo hướng **đẹp kiểu gọn gàng, trung tính** thì **{second.Ten}** dễ hợp hơn." : $"Nếu xét theo hướng **đẹp kiểu gọn gàng, trung tính** thì **{second.Ten}** dễ hợp hơn.";
            return isFollowUpCompare ? "Nếu xét riêng về **kiểu dáng** thì hai mẫu này khá gần nhau, chỉ khác ở việc một mẫu thiên thanh lịch hơn còn mẫu kia thiên thực dụng hơn." : "Nếu xét riêng về **kiểu dáng** thì hai mẫu này khá gần nhau, và thường sẽ khác nhau ở gu: một bên thiên thanh lịch hơn, một bên thiên thực dụng hơn.";
        }

        private static string BuildWorkVerdict(ProductSummaryDto first, ProductSummaryDto second, bool isFollowUpCompare)
        {
            var firstScore = ScoreWorkCandidate(first);
            var secondScore = ScoreWorkCandidate(second);

            if (firstScore > secondScore)
            {
                return isFollowUpCompare
                    ? $"Nếu dùng để **đi làm hằng ngày**, mình nghiêng về **{first.Ten}** hơn."
                    : $"Nếu ưu tiên **đi làm hằng ngày**, mình nghiêng về **{first.Ten}** hơn.";
            }

            if (secondScore > firstScore)
            {
                return isFollowUpCompare
                    ? $"Nếu dùng để **đi làm hằng ngày**, mình nghiêng về **{second.Ten}** hơn."
                    : $"Nếu ưu tiên **đi làm hằng ngày**, mình nghiêng về **{second.Ten}** hơn.";
            }

            var cheaper = first.Gia <= second.Gia ? first : second;

            return isFollowUpCompare
                ? $"Nếu dùng để **đi làm hằng ngày**, hai mẫu đều ổn; mình nghiêng nhẹ về **{cheaper.Ten}** vì chi phí dễ chịu hơn."
                : $"Nếu ưu tiên **đi làm hằng ngày**, hai mẫu đều ổn; mình nghiêng nhẹ về **{cheaper.Ten}** vì chi phí dễ chịu hơn.";
        }

        private static int ScoreWorkCandidate(ProductSummaryDto product)
        {
            var name = product.Ten ?? string.Empty;
            var score = 0;

            if (ContainsAny(name, "Vision", "Future", "Wave", "Sirius"))
                score += 35;

            if (ContainsAny(name, "Freego", "Lead", "Air Blade"))
                score += 30;

            if (ContainsAny(name, "SH", "PCX"))
                score += 12;

            if (ContainsAny(name, "Winner", "Exciter", "Raider"))
                score -= 8;

            if (product.Gia <= 35_000_000m)
                score += 10;
            else if (product.Gia <= 50_000_000m)
                score += 5;

            return score;
        }
        private static string BuildSchoolVerdict(ProductSummaryDto first, ProductSummaryDto second, bool isFollowUpCompare)
        {
            if (ContainsAny(first.Ten, "Vision", "Wave", "Sirius") && !ContainsAny(second.Ten, "Vision", "Wave", "Sirius"))
                return isFollowUpCompare ? $"Nếu xét theo hướng **đi học / sinh viên** thì **{first.Ten}** dễ cân nhắc hơn." : $"Nếu ưu tiên **đi học / sinh viên** thì **{first.Ten}** dễ cân nhắc hơn.";
            if (ContainsAny(second.Ten, "Vision", "Wave", "Sirius") && !ContainsAny(first.Ten, "Vision", "Wave", "Sirius"))
                return isFollowUpCompare ? $"Nếu xét theo hướng **đi học / sinh viên** thì **{second.Ten}** dễ cân nhắc hơn." : $"Nếu ưu tiên **đi học / sinh viên** thì **{second.Ten}** dễ cân nhắc hơn.";
            return isFollowUpCompare ? "Nếu xét theo hướng **đi học** thì mình sẽ ưu tiên mẫu dễ đi và chi phí dùng lâu dài hơn." : "Nếu xét theo hướng **đi học**, mình sẽ ưu tiên mẫu dễ đi và chi phí dùng lâu dài hơn.";
        }

        private static string BuildGeneralVerdict(ProductSummaryDto first, ProductSummaryDto second, bool isFollowUpCompare)
        {
            if (first.Gia < second.Gia)
                return isFollowUpCompare ? $"Nếu ưu tiên **giá mềm hơn** thì **{first.Ten}** lợi thế hơn." : $"Nếu bạn ưu tiên **giá mềm hơn** thì **{first.Ten}** lợi thế hơn; còn nếu muốn cân nhắc theo cảm giác xe hoặc tiện ích thì mình có thể lọc tiếp cho bạn.";
            if (second.Gia < first.Gia)
                return isFollowUpCompare ? $"Nếu ưu tiên **giá mềm hơn** thì **{second.Ten}** lợi thế hơn." : $"Nếu bạn ưu tiên **giá mềm hơn** thì **{second.Ten}** lợi thế hơn; còn nếu muốn cân nhắc theo cảm giác xe hoặc tiện ích thì mình có thể lọc tiếp cho bạn.";
            return isFollowUpCompare ? "Hai mẫu này đang khá ngang nhau ở dữ liệu cơ bản." : "Hai mẫu này đang khá ngang nhau ở dữ liệu cơ bản, nên có thể chốt tiếp theo tiêu chí như cốp rộng, dễ chống chân, đi làm hay tiết kiệm xăng.";
        }

        private static string? ExtractShortHintForFollowUp(string? ragContext, string feature)
        {
            if (string.IsNullOrWhiteSpace(ragContext))
                return null;
            if (feature == "low_seat") return "Nếu bạn thấp người hoặc hay dừng đèn đỏ nhiều thì mẫu gọn và dễ kiểm soát sẽ lợi thế hơn.";
            if (feature == "storage") return "Nếu bạn hay mang đồ hoặc đi làm hằng ngày thì tiêu chí cốp sẽ đáng ưu tiên hơn.";
            if (feature == "female_fit") return "Nếu bạn thích dáng mềm và thiên nữ tính hơn thì nên ưu tiên mẫu có kiểu dáng thanh lịch hơn.";
            return null;
        }

        private static bool LooksLikeAlternativeRecommendationRequest(string message)
        {
            if (string.IsNullOrWhiteSpace(message))
                return false;

            var text = NormalizeText(message);

            bool asksOtherOption =
                text.Contains("con xe nao") ||
                text.Contains("xe nao") ||
                text.Contains("mau nao") ||
                text.Contains("con nao") ||
                text.Contains("xe khac") ||
                text.Contains("mau khac") ||
                text.Contains("con khac");

            bool asksCheaper =
                text.Contains("re hon") ||
                text.Contains("mem hon") ||
                text.Contains("thap hon") ||
                text.Contains("it tien hon");

            return asksOtherOption && asksCheaper;
        }
        private static readonly Dictionary<string, string[]> FeatureKeywordMap = new()
        {
            ["female_fit"] = new[] { "nu", "cho nu", "xe nu", "hop nu", "nu tinh", "nhe", "de di", "thap" },
            ["storage"] = new[] { "cop", "cop rong", "dung do", "mang do", "chua do" },
        ["fuel_saving"] = new[] {
    "tiet kiem xang",
    "hao xang",
    "it hao xang",
    "an xang",
    "an xang it",
    "do hao xang"
},
        ["power"] = new[] { "manh", "khoe", "may khoe", "boc", "tang toc" },
        ["work_fit"] = new[] { "di lam", "cong viec", "di lam hang ngay", "hop di lam" },
        ["school_fit"] = new[] { "di hoc", "sinh vien", "hoc sinh" },
        ["city_fit"] = new[] { "di pho", "do thi", "noi thanh", "linh hoat" },
            ["distance_fit"] = new[] { "di xa", "duong dai", "phuot", "di tour" },
            ["durability"] = new[] { "ben", "it hong", "de bao duong", "phu tung" },
            ["value"] = new[] { "dang mua", "gia tri", "kinh te", "hop tien", "on hon", "tot hon" },
            ["design_fit"] = new[] { "dep", "kieu dang", "thanh lich", "tre trung", "ca tinh" },
            ["ride_comfort"] = new[] { "di em", "ngoi em", "em ai", "thoai mai" }
        };
        private static bool LooksLikeComparePriceFollowUp(
    string message,
    ParsedIntent intent,
    CustomerPreferenceProfile profile)
        {
            var text = NormalizeText(message);

            bool hasCompareContext =
                profile?.HasActiveCompareContext == true &&
                profile.LastComparedProducts != null &&
                profile.LastComparedProducts.Count >= 2;

            bool asksPriceCompare =
                string.Equals(intent?.ComparisonFeature, "price", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(intent?.FollowUpType, "compare_feature", StringComparison.OrdinalIgnoreCase) ||
                ContainsAny(text,
                    "gia xe nao re hon",
                    "xe nao re hon",
                    "mau nao re hon",
                    "con nao re hon",
                    "cai nao re hon");

            return hasCompareContext && asksPriceCompare;
        }
        private static string? DetectFeature(string message)
        {
            var text = NormalizeText(message);

            foreach (var kvp in FeatureKeywordMap)
            {
                if (kvp.Value.Any(k => text.Contains(k)))
                    return kvp.Key;
            }

            return null;
        }
        private static bool ContainsAny(string text, params string[] keywords)
        {
            return keywords.Any(k => text.Contains(k, StringComparison.OrdinalIgnoreCase));
        }
        private static string BuildPowerVerdict(ProductSummaryDto first, ProductSummaryDto second, bool isFollowUpCompare)
        {
            bool firstStrong = ContainsAny(first.Ten, "Air Blade", "Winner", "Exciter", "Raider", "Vario", "PCX", "SH");
            bool secondStrong = ContainsAny(second.Ten, "Air Blade", "Winner", "Exciter", "Raider", "Vario", "PCX", "SH");

            if (firstStrong && !secondStrong)
                return $"Nếu ưu tiên **máy khỏe / cảm giác bốc hơn** thì **{first.Ten}** nhỉnh hơn.";
            if (secondStrong && !firstStrong)
                return $"Nếu ưu tiên **máy khỏe / cảm giác bốc hơn** thì **{second.Ten}** nhỉnh hơn.";

            return "Về độ mạnh, hai mẫu này không chênh quá nhiều trong nhu cầu đi hằng ngày.";
        }

        private static string BuildCityVerdict(ProductSummaryDto first, ProductSummaryDto second, bool isFollowUpCompare)
        {
            bool firstCity = ContainsAny(first.Ten, "Vision", "Janus", "Latte", "Zip", "Attila", "Shark", "Freego");
            bool secondCity = ContainsAny(second.Ten, "Vision", "Janus", "Latte", "Zip", "Attila", "Shark", "Freego");

            if (firstCity && !secondCity)
                return $"Nếu chủ yếu **đi phố**, mình nghiêng về **{first.Ten}** vì gọn và dễ xoay xở hơn.";
            if (secondCity && !firstCity)
                return $"Nếu chủ yếu **đi phố**, mình nghiêng về **{second.Ten}** vì gọn và dễ xoay xở hơn.";

            return "Nếu đi phố hằng ngày, cả hai đều dùng ổn; nên chốt thêm theo giá, độ nhẹ hoặc cốp xe.";
        }

        private static string BuildDistanceVerdict(ProductSummaryDto first, ProductSummaryDto second, bool isFollowUpCompare)
        {
            bool firstDistance = ContainsAny(first.Ten, "Air Blade", "Future", "Winner", "Exciter", "PCX", "SH", "Freego");
            bool secondDistance = ContainsAny(second.Ten, "Air Blade", "Future", "Winner", "Exciter", "PCX", "SH", "Freego");

            if (firstDistance && !secondDistance)
                return $"Nếu hay **đi xa / đi đường dài**, **{first.Ten}** sẽ hợp hơn.";
            if (secondDistance && !firstDistance)
                return $"Nếu hay **đi xa / đi đường dài**, **{second.Ten}** sẽ hợp hơn.";

            return "Nếu chỉ thỉnh thoảng đi xa, hai mẫu này đều cân nhắc được; còn đi xa thường xuyên thì nên ưu tiên mẫu đầm và máy khỏe hơn.";
        }

        private static string BuildDurabilityVerdict(ProductSummaryDto first, ProductSummaryDto second, bool isFollowUpCompare)
        {
            bool firstHonda = ContainsAny(first.Ten, "Honda");
            bool secondHonda = ContainsAny(second.Ten, "Honda");

            if (firstHonda && !secondHonda)
                return $"Nếu ưu tiên **độ bền / dễ dùng lâu dài**, mình nghiêng về **{first.Ten}**.";
            if (secondHonda && !firstHonda)
                return $"Nếu ưu tiên **độ bền / dễ dùng lâu dài**, mình nghiêng về **{second.Ten}**.";

            return "Về độ bền, hai mẫu này đều dùng ổn; nên cân nhắc thêm chi phí bảo dưỡng và độ phổ biến phụ tùng.";
        }

        private static string BuildValueVerdict(ProductSummaryDto first, ProductSummaryDto second, bool isFollowUpCompare)
        {
            var betterValue = first.Gia <= second.Gia ? first : second;
            return $"Nếu xét **đáng mua trong tầm giá**, mình nghiêng về **{betterValue.Ten}** vì giá mềm hơn và dễ cân nhắc hơn.";
        }
        private static bool LooksLikeRemoveWeakRequest(string message)
        {
            var text = NormalizeText(message);

            return
                (text.Contains("yeu") || text.Contains("khong manh") || text.Contains("may yeu")) &&
                (text.Contains("bo") || text.Contains("loai") || text.Contains("ne") || text.Contains("khong chon"));
        }

        private static ProductSummaryDto PickStrongerProduct(ProductSummaryDto first, ProductSummaryDto second)
        {
            var firstScore = GetPowerScore(first);
            var secondScore = GetPowerScore(second);

            if (firstScore == secondScore)
            {
                return first.CC.GetValueOrDefault() >= second.CC.GetValueOrDefault()
                    ? first
                    : second;
            }

            return firstScore > secondScore ? first : second;
        }

        private static int GetPowerScore(ProductSummaryDto product)
        {
            var name = product.Ten ?? string.Empty;
            var score = 0;

            if (product.CC.HasValue)
                score += product.CC.Value;

            if (ContainsAny(name, "PCX", "Air Blade", "SH", "Vario"))
                score += 40;

            if (ContainsAny(name, "Winner", "Exciter", "Raider", "CBR", "Rebel"))
                score += 50;

            if (ContainsAny(name, "Vision", "Janus", "Zip", "Liberty", "Latte", "Grande"))
                score -= 20;

            return score;
        }
        private static bool HasExplicitProductNameInMessage(string message)
        {
            var text = NormalizeText(message);

            return ProductAliases.Keys.Any(alias =>
                !string.IsNullOrWhiteSpace(alias) &&
                text.Contains(alias, StringComparison.OrdinalIgnoreCase));
        }
        private static bool LooksLikePickOneRequest(string message)
        {
            if (string.IsNullOrWhiteSpace(message)) return false;

            var text = NormalizeText(message);

            return
                text.Contains("chon 1") ||
                text.Contains("chon mot") ||
                text.Contains("lay 1") ||
                text.Contains("chon xe") ||
                text.Contains("chot xe") ||
                text.Contains("chon giup");
        }
        private static string BuildFeatureLabel(string feature)
        {
            return feature switch
            {
                "power" => "máy khỏe / bốc hơn",
                "fuel_saving" => "tiết kiệm xăng",
                "storage" => "cốp rộng",
                "female_fit" => "hợp nữ",
                "low_seat" => "dễ chống chân",
                "work_fit" => "đi làm",
                "school_fit" => "đi học",
                "city_fit" => "đi phố",
                "distance_fit" => "đi xa",
                "durability" => "độ bền / dễ bảo dưỡng",
                "value" => "đáng mua trong tầm giá",
                "design_fit" => "kiểu dáng",
                "ride_comfort" => "độ êm / thoải mái",
                "easy_control" => "độ dễ đi",
                _ => "tiêu chí hiện tại"
            };
        }
        private static List<string> ResolveOrdinalProductReferences(
    string message,
    CustomerPreferenceProfile? profile)
        {
            var text = NormalizeText(message);

            var hasCompareOrdinal =
           text.Contains("xe dau") ||
           text.Contains("mau dau") ||
           text.Contains("dau tien") ||
           text.Contains("xe cuoi") ||
           text.Contains("mau cuoi") ||
           text.Contains("cuoi cung") ||
           text.Contains("cuoi");

            var source =
                hasCompareOrdinal &&
                profile?.HasActiveCompareContext == true &&
                profile.LastComparedProducts != null &&
                profile.LastComparedProducts.Count >= 2
                    ? profile.LastComparedProducts
                    : profile?.CurrentRecommendedProducts?.Count > 0 ? profile.CurrentRecommendedProducts
                    : profile?.LastRecommendedProducts?.Count > 0 ? profile.LastRecommendedProducts
                    : profile?.BaseRecommendedProducts?.Count > 0 ? profile.BaseRecommendedProducts
                    : new List<string>();

            if (source.Count == 0)
                return new List<string>();

            var result = new List<string>();

            void AddIfValid(int index)
            {
                if (index >= 0 && index < source.Count)
                    result.Add(source[index]);
            }

            int ToIndex(string token)
            {
                token = NormalizeText(token);

                return token switch
                {
                    "1" or "nhat" => 0,
                    "2" or "hai" => 1,
                    "3" or "ba" => 2,
                    "4" or "tu" => 3,
                    "5" or "nam" => 4,
                    _ => -1
                };
            }
            if ((text.Contains("xe dau") || text.Contains("mau dau") || text.Contains("dau tien")) &&
    (text.Contains("xe cuoi") || text.Contains("mau cuoi") || text.Contains("cuoi cung")))
            {
                AddIfValid(0);
                AddIfValid(source.Count - 1);
            }
            if (text.Contains("2 xe dau") ||
    text.Contains("hai xe dau") ||
    text.Contains("2 mau dau") ||
    text.Contains("hai mau dau"))
            {
                AddIfValid(0);
                AddIfValid(1);
            }
            var matches = Regex.Matches(
                text,
                @"\b(?:xe|mau|con)?\s*(?:thu\s*)?(1|2|3|4|5|nhat|hai|ba|tu|nam)\b",
                RegexOptions.IgnoreCase);

            foreach (Match match in matches)
            {
                var index = ToIndex(match.Groups[1].Value);
                AddIfValid(index);
            }

            if (ContainsAny(text, "xe dau tien", "mau dau tien", "con dau tien"))
                AddIfValid(0);

            return result
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        private static bool HasOrdinalReferenceInMessage(string message)
        {
            var text = NormalizeText(message);

            return text.Contains("xe dau") ||
                   text.Contains("mau dau") ||
                   text.Contains("con dau") ||
                   text.Contains("dau tien") ||
                   text.Contains("xe cuoi") ||
                   text.Contains("mau cuoi") ||
                   text.Contains("con cuoi") ||
                   text.Contains("cuoi cung") ||
                   text.Contains("xe 1") ||
                   text.Contains("xe thu 1") ||
                   text.Contains("xe dau tien") ||
                   text.Contains("mau dau tien") ||
                   text.Contains("xe 2") ||
                   text.Contains("xe thu 2") ||
                   text.Contains("xe thu hai") ||
                   text.Contains("mau thu 2") ||
                   text.Contains("mau thu hai") ||
                   text.Contains("xe 3") ||
                   text.Contains("xe thu 3") ||
                   text.Contains("xe thu ba") ||
                   text.Contains("mau thu 3") ||
                   text.Contains("mau thu ba");
        }
        private static int? DetectRequestedCompareCount(string message)
        {
            var text = NormalizeText(message);

            if (
                text.Contains("ca 3") ||
                text.Contains("3 mau") ||
                text.Contains("3 xe") ||
                text.Contains("ba mau") ||
                text.Contains("ba xe")
            )
                return 3;

            if (
                text.Contains("ca 4") ||
                text.Contains("4 mau") ||
                text.Contains("4 xe") ||
                text.Contains("bon mau") ||
                text.Contains("bon xe")
            )
                return 4;

            return null;
        }
        private static string BlankIfEmpty(string? value)
        {
            return string.IsNullOrWhiteSpace(value) ? "Đang cập nhật" : value.Trim();
        }

        private static string EscapeTableCell(string value)
        {
            return (value ?? string.Empty).Replace("|", "/").Replace("\r", " ").Replace("\n", " ").Trim();
        }
        private static bool LooksLikeAlternativeOptionRequest(string message)
        {
            var text = NormalizeText(message);

            bool asksOther =
                text.Contains("xe khac") ||
                text.Contains("mau khac") ||
                text.Contains("con khac") ||
                text.Contains("lua chon khac") ||
                text.Contains("con xe nao") ||
                text.Contains("xe nao khac") ||
                text.Contains("mau nao khac");

            bool asksRelative =
                text.Contains("re hon") ||
                text.Contains("mem hon") ||
                text.Contains("gia thap hon") ||
                text.Contains("thap hon");

            return asksOther && asksRelative;
        }
        private static bool LooksLikeCompareWithContext(string message)
        {
            var text = NormalizeText(message);

            return text.Contains("so sanh") ||
                   text.Contains("so voi") ||
                   text.StartsWith("voi ") ||
                   text.Contains(" voi ") ||
                   text.Contains("khac gi") ||
                   text.Contains("hon ") ||
                   text.Contains("tot hon") ||
                   text.Contains("re hon") ||
                   text.Contains("dat hon");
        }

        private static string? FirstNonEmpty(params string?[] values)
        {
            return values.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
        }

        private static string? ExtractUnknownComparisonTarget(string message, IReadOnlyCollection<string> knownTargets)
        {
            var text = NormalizeText(message);
            if (string.IsNullOrWhiteSpace(text) || knownTargets.Count == 0)
                return null;

            var match = Regex.Match(
                text,
                @"\b(?:voi|va)\s+(?:xe\s+|mau\s+|con\s+)?(?<target>[a-z0-9][a-z0-9\s]{1,40})$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

            if (!match.Success)
                return null;

            var candidate = match.Groups["target"].Value.Trim();
            candidate = Regex.Replace(candidate, @"\b(gia|bao nhieu|con hang|khong|thi sao)\b", " ", RegexOptions.IgnoreCase);
            candidate = Regex.Replace(candidate, @"\s+", " ").Trim();

            if (string.IsNullOrWhiteSpace(candidate))
                return null;

            if (knownTargets.Any(target =>
                    NormalizeText(target).Contains(candidate, StringComparison.OrdinalIgnoreCase) ||
                    candidate.Contains(NormalizeText(target), StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }

            if (ProductAliases.ContainsKey(candidate))
                return null;

            return candidate;
        }
    }
}
