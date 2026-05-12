using System.Text;
using Chatbot.API.Helpers;
using Chatbot.API.Models.Intent;
using Chatbot.API.Models.Responses;
using Chatbot.API.Models.ToolApi;
using Chatbot.API.Services.Interfaces;
using Chatbot.API.Tools;

namespace Chatbot.API.Services
{
    public class RecommendationFollowUpService : IRecommendationFollowUpService
    {
        private readonly IWebBanXeMayToolClient _toolClient;
        private readonly IProductRecommendationService _productRecommendationService;
        private readonly IConversationPreferenceService _conversationPreferenceService;
        private readonly ILogger<RecommendationFollowUpService> _logger;

        public RecommendationFollowUpService(
            IWebBanXeMayToolClient toolClient,
            IProductRecommendationService productRecommendationService,
            IConversationPreferenceService conversationPreferenceService,
            ILogger<RecommendationFollowUpService> logger)
        {
            _toolClient = toolClient;
            _productRecommendationService = productRecommendationService;
            _conversationPreferenceService = conversationPreferenceService;
            _logger = logger;
        }
            public async Task<ChatResponse?> HandleAsync(
    string conversationId,
    string normalizedMessage,
    ParsedIntent intent,
    CustomerPreferenceProfile profile)
        {
            if (string.Equals(intent.FollowUpType, "rank_current_list", StringComparison.OrdinalIgnoreCase) ||
    intent.IsProductRankingQuery)
            {
                return await HandleRankCurrentListAsync(
                    conversationId,
                    normalizedMessage,
                    intent,
                    profile);
            }
            bool isPickBest =
    string.Equals(intent.FollowUpType, "pick_best", StringComparison.OrdinalIgnoreCase);

            if (!profile.HasActiveRecommendationContext && !isPickBest)
            {
                _logger.LogInformation(
                    "Follow-up rerank skipped because recommendation context is inactive. ConversationId: {ConversationId}",
                    conversationId);

                return null;
            }

            var sourceNames = BuildFollowUpSourceNames(profile, normalizedMessage, intent);

            if (sourceNames == null || sourceNames.Count == 0)
            {
                _logger.LogInformation(
                    "Follow-up rerank skipped because no recommended products available. ConversationId: {ConversationId}",
                    conversationId);

                return null;
            }

            if (LooksLikeVagueProductReference(normalizedMessage) && sourceNames.Count > 1)
            {
                return new ChatResponse
                {
                    Success = true,
                    ConversationId = conversationId,
                    UsedAI = false,
                    Reply = BuildAmbiguousProductReferenceReply(sourceNames)
                };
            }

            var allowedNames = sourceNames
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            _logger.LogInformation(
                "Follow-up rerank started. ConversationId: {ConversationId}, AllowedProducts: {AllowedProducts}",
                conversationId,
                string.Join(", ", allowedNames));

            var products = new List<ProductSummaryDto>();
           
            foreach (var name in allowedNames)
            {
                var result = await _toolClient.SearchProductsAsync(name, 3);

                var matched = result?.Items?
                    .OrderByDescending(x => string.Equals(x.Ten, name, StringComparison.OrdinalIgnoreCase))
                    .ThenByDescending(x => (x.Ten ?? string.Empty).Contains(name, StringComparison.OrdinalIgnoreCase))
                    .FirstOrDefault();

                if (matched != null)
                {
                    products.Add(matched);
                }
                else
                {
                    _logger.LogInformation(
                        "Follow-up rerank could not find product by name. ConversationId: {ConversationId}, ProductName: {ProductName}",
                        conversationId,
                        name);
                }
            }

            products = products
                .Where(x => !string.IsNullOrWhiteSpace(x.Ten) && allowedNames.Contains(x.Ten))
                .GroupBy(x => x.Ten, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList();

            var resolvedProducts = products
    .Where(x => !string.IsNullOrWhiteSpace(x.Ten) && allowedNames.Contains(x.Ten))
    .GroupBy(x => x.Id)
    .Select(g => g.First())
    .ToList();

            products = isPickBest
                ? resolvedProducts
                : ProductExclusionHelper.ApplyExclusions(resolvedProducts, intent, profile);

            _logger.LogInformation(
                "Follow-up rerank candidates after strict filter. ConversationId: {ConversationId}, Count: {Count}, Products: {Products}",
                conversationId,
                products.Count,
                string.Join(", ", products.Select(x => x.Ten)));

            if (products.Count == 0)
            {
                if (HasExclusionIntent(intent))
                {
                    _logger.LogInformation(
                        "Follow-up exclusion emptied old recommendation list. Loading broad candidates. ConversationId: {ConversationId}",
                        conversationId);

                    products = await LoadBroadCandidatesForExclusionAsync();
                    products = ProductExclusionHelper.ApplyExclusions(products, intent, profile);
                }

                if (products.Count == 0)
                {
                    return null;
                }
            }
            if (!string.IsNullOrWhiteSpace(intent.Brand))
            {
                products = products
                    .Where(x => string.Equals(x.ThuongHieu, intent.Brand, StringComparison.OrdinalIgnoreCase))
                    .ToList();
            }

            if (!string.IsNullOrWhiteSpace(intent.Category))
            {
                products = products
                    .Where(x => IsSameCategory(x.Loai, intent.Category))
                    .ToList();
            }

            if (intent.ExcludedBrands.Any())
            {
                products = products
                    .Where(x => !intent.ExcludedBrands.Any(ex =>
                        string.Equals(x.ThuongHieu, ex, StringComparison.OrdinalIgnoreCase)))
                    .ToList();
            }

            if (intent.ExcludedCategories.Any())
            {
                products = products
                    .Where(x => !intent.ExcludedCategories.Any(ex => IsSameCategory(x.Loai, ex)))
                    .ToList();
            }
            products = ProductExclusionHelper.ApplyExclusions(products, intent, profile);

            if (products.Count == 0)
            {
                if (HasExclusionIntent(intent))
                {
                    _logger.LogInformation(
                        "Follow-up candidates empty after exclusions. Reloading broad candidates. ConversationId: {ConversationId}",
                        conversationId);

                    products = await LoadBroadCandidatesForExclusionAsync();
                    products = ProductExclusionHelper.ApplyExclusions(products, intent, profile);
                }

                if (products.Count == 0)
                {
                    return new ChatResponse
                    {
                        Success = true,
                        ConversationId = conversationId,
                        UsedAI = false,
                        Reply = BuildNoMatchReply(intent)
                    };
                }
            }
            bool hasExplicitPriceRefinement =
     intent.FilterType == PriceFilterType.MaxOnly ||
     intent.FilterType == PriceFilterType.MinOnly ||
     intent.FilterType == PriceFilterType.Range ||
     intent.FilterType == PriceFilterType.Around;

            if (hasExplicitPriceRefinement)
            {
                products = ProductPriceFilterHelper.ApplyStrictPriceFilter(products, intent);
            }

            if (products.Count == 0)
            {
                return new ChatResponse
                {
                    Success = true,
                    ConversationId = conversationId,
                    UsedAI = false,
                    Reply = BuildNoMatchReply(intent)
                };
            }
            bool wantsAlternative =
    normalizedMessage.Contains("mau khac") ||
    normalizedMessage.Contains("xe khac") ||
    normalizedMessage.Contains("khac di") ||
    normalizedMessage.Contains("doi mau khac") ||
    normalizedMessage.Contains("con mau nao khac");

            if (wantsAlternative && profile.CurrentRecommendedProducts != null && profile.CurrentRecommendedProducts.Count > 0)
            {
                var currentTop = profile.CurrentRecommendedProducts.FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(currentTop))
                {
                    var filteredAlternatives = products
                        .Where(x => !string.Equals(x.Ten, currentTop, StringComparison.OrdinalIgnoreCase))
                        .ToList();

                    if (filteredAlternatives.Count > 0)
                    {
                        products = filteredAlternatives;
                    }
                }
            }
            var normalizedText = NormalizeText(normalizedMessage);

            if (LooksLikeCheaperQuestion(normalizedText))
            {
                var cheapest = products
                    .OrderBy(x => x.Gia)
                    .ThenByDescending(x => x.SoLuong)
                    .FirstOrDefault();

                if (cheapest != null)
                {
                    await _conversationPreferenceService.UpdateCurrentRecommendedProductsAsync(
                        conversationId,
                        new List<ProductSummaryDto> { cheapest },
                        "followup_price");

                    return new ChatResponse
                    {
                        Success = true,
                        ConversationId = conversationId,
                        UsedAI = false,
                        Reply =
                            $"Trong nhóm này, **{cheapest.Ten}** rẻ hơn với giá khoảng **{cheapest.Gia:N0} VNĐ**.\n\n" +
                            "Mẫu này phù hợp nếu bạn muốn tiết kiệm chi phí hơn.",
                        Products = new List<ChatProductCard>
            {
                ChatProductCardMapper.Map(cheapest)
            }
                    };
                }
            }

            if (LooksLikeMoreExpensiveQuestion(normalizedText))
            {
                var mostExpensive = products
                    .OrderByDescending(x => x.Gia)
                    .ThenByDescending(x => x.SoLuong)
                    .FirstOrDefault();

                if (mostExpensive != null)
                {
                    await _conversationPreferenceService.UpdateCurrentRecommendedProductsAsync(
                        conversationId,
                        new List<ProductSummaryDto> { mostExpensive },
                        "followup_price");

                    return new ChatResponse
                    {
                        Success = true,
                        ConversationId = conversationId,
                        UsedAI = false,
                        Reply =
                            $"Trong nhóm này, **{mostExpensive.Ten}** có giá cao hơn, khoảng **{mostExpensive.Gia:N0} VNĐ**.\n\n" +
                            "Mẫu này phù hợp nếu bạn muốn cân nhắc lựa chọn cao hơn trong nhóm.",
                        Products = new List<ChatProductCard>
            {
                ChatProductCardMapper.Map(mostExpensive)
            }
                    };
                }
            }
            products = ApplyFollowUpSemanticOrdering(products, intent, normalizedMessage);
            var reranked = _productRecommendationService.RankProducts(
                            products,
                intent,
                profile,
                normalizedMessage,
                take: Math.Min(4, products.Count));

            if (reranked == null || reranked.Count == 0)
            {
                return null;
            }
            if (LooksLikePowerQuestion(normalizedMessage))
            {
                var bestPower = products
                    .OrderByDescending(GetEngineStrengthScore)
                    .ThenByDescending(x => x.Gia)
                    .ThenByDescending(x => x.SoLuong)
                    .FirstOrDefault();

                if (bestPower != null)
                {
                    await _conversationPreferenceService.UpdateCurrentRecommendedProductsAsync(
                        conversationId,
                        new List<ProductSummaryDto> { bestPower },
                        "followup_power");

                    return new ChatResponse
                    {
                        Success = true,
                        ConversationId = conversationId,
                        UsedAI = false,
                        Reply =
                            $"Nếu xét máy khỏe hơn trong nhóm vừa gợi ý, mình nghiêng về **{bestPower.Ten}**.\n\n" +
                            $"Mẫu này phù hợp hơn nếu bạn muốn cảm giác chạy mạnh và chắc hơn.",
                        Products = new List<ChatProductCard>
            {
                ChatProductCardMapper.Map(bestPower)
            }
                    };
                }
            }
            if (string.Equals(intent.FollowUpType, "pick_best", StringComparison.OrdinalIgnoreCase))
            {
                var best = reranked.First();

                await _conversationPreferenceService.UpdateCurrentRecommendedProductsAsync(
                    conversationId,
                    new List<ProductSummaryDto> { best },
                    "pick_best");

                string reason;

                // 🔥 Detect tiêu chí chính từ intent + message
                bool isFemale =
                    intent.PrefersFemaleStyle ||
                    (!string.IsNullOrWhiteSpace(intent.Target) &&
                     (intent.Target.Contains("nữ") || intent.Target.Contains("nu"))) ||
                    normalizedMessage.Contains("nu");

                if (isFemale)
                {
                    reason = $"{best.Ten} hợp nữ hơn trong nhóm này vì dáng xe gọn, dễ điều khiển và phù hợp đi phố.";
                }
                else if (normalizedMessage.Contains("tiet kiem") || normalizedMessage.Contains("it hao xang"))
                {
                    reason = BuildPickBestReasonByFeature(best, "fuel_saving");
                }
                else if (normalizedMessage.Contains("ben") || normalizedMessage.Contains("it hong") || normalizedMessage.Contains("bao duong"))
                {
                    reason = BuildPickBestReasonByFeature(best, "durability");
                }
                else if (normalizedMessage.Contains("manh") || normalizedMessage.Contains("khoe"))
                {
                    reason = $"{best.Ten} có động cơ mạnh hơn và cảm giác lái đầm hơn.";
                }
                else
                {
                    reason = $"{best.Ten} đang cân bằng tốt giữa giá, độ dễ dùng và nhu cầu hằng ngày.";
                }

                return new ChatResponse
                {
                    Success = true,
                    ConversationId = conversationId,
                    UsedAI = false,
                    Reply =
                        $"Nếu phải chọn 1 mẫu phù hợp nhất trong nhóm vừa gợi ý, mình sẽ chốt **{best.Ten}**.\n\n" +
                        $"Lý do: {reason} (giá khoảng **{best.Gia:N0} VNĐ**).\n\n" +
                        $"Bạn có thể bấm xem chi tiết mẫu này để kiểm tra thêm trước khi quyết định.",
                    Products = new List<ChatProductCard>
    {
        ChatProductCardMapper.Map(best)
    }
                };
            }

            var reply = BuildReply(reranked, intent, normalizedMessage, _productRecommendationService);
            await _conversationPreferenceService.UpdateCurrentRecommendedProductsAsync(
    conversationId,
    reranked,
    "followup");
            return new ChatResponse
            {
                Success = true,
                ConversationId = conversationId,
                UsedAI = false,
                Reply = reply,
                Products = ChatProductCardMapper.MapMany(reranked, 4)
            };
        }
        private static string BuildReply(
     IReadOnlyList<ProductSummaryDto> items,
     ParsedIntent intent,
     string normalizedMessage,
     IProductRecommendationService productRecommendationService)
        {
            var top = items[0];
            var backups = items.Skip(1).Take(2).ToList();
            bool wantsAlternativeTone =
    !string.IsNullOrWhiteSpace(normalizedMessage) &&
    (
        normalizedMessage.Contains("mau khac") ||
        normalizedMessage.Contains("xe khac") ||
        normalizedMessage.Contains("khac di") ||
        normalizedMessage.Contains("doi mau khac") ||
        normalizedMessage.Contains("con mau nao khac")
    );
            var focusLabel = intent.ComparisonFeature switch
            {
                "storage" => "cốp rộng",
                "low_seat" => "dễ chống chân",
                "fuel_saving" => "tiết kiệm xăng",
                "female_fit" => "hợp nữ",
                "work_fit" => "thực dụng / đi làm hằng ngày",
                "school_fit" => "đi học / sinh viên",
                "ride_comfort" => "đi êm",
                _ => null
            };
            if (focusLabel == null)
            {
                if (intent.WantsLargeStorage) focusLabel = "cốp rộng";
                else if (intent.NeedsLowSeat || intent.WantsEasyControl) focusLabel = "dễ chống chân";
                else if (intent.WantsFuelSaving) focusLabel = "tiết kiệm xăng";
                else if (intent.PrefersFemaleStyle || (!string.IsNullOrWhiteSpace(intent.Target) && intent.Target.Contains("nữ")))
                    focusLabel = "hợp nữ";
                else if (intent.ForWork) focusLabel = "đi làm hằng ngày";
                else if (intent.ForSchool) focusLabel = "đi học / sinh viên";
            }
            var topReason = productRecommendationService.BuildMainReason(top, intent);

            string intro;

            if (intent.FilterType == PriceFilterType.MaxOnly && intent.PriceMax.HasValue)
            {
                intro = $"Trong các mẫu vừa rồi, nếu giữ mức **dưới {intent.PriceMax.Value:N0} VNĐ** thì mình nghiêng hơn về **{top.Ten}** ({top.Gia:N0} VNĐ), vì mẫu này {topReason}.";
            }
            else if (intent.FilterType == PriceFilterType.MinOnly && intent.PriceMin.HasValue)
            {
                intro = $"Trong các mẫu vừa rồi, nếu xét các mẫu **từ {intent.PriceMin.Value:N0} VNĐ trở lên** thì mình nghiêng hơn về **{top.Ten}** ({top.Gia:N0} VNĐ), vì mẫu này {topReason}.";
            }
            else if (intent.FilterType == PriceFilterType.Range &&
                     intent.PriceMin.HasValue &&
                     intent.PriceMax.HasValue)
            {
                intro = $"Trong các mẫu vừa rồi, nếu lọc trong khoảng **{intent.PriceMin.Value:N0} - {intent.PriceMax.Value:N0} VNĐ** thì mình nghiêng hơn về **{top.Ten}** ({top.Gia:N0} VNĐ), vì mẫu này {topReason}.";
            }
            else if (intent.FilterType == PriceFilterType.Around && intent.TargetPrice.HasValue)
            {
                intro = $"Trong các mẫu vừa rồi, nếu ưu tiên quanh mức **{intent.TargetPrice.Value:N0} VNĐ** thì mình nghiêng hơn về **{top.Ten}** ({top.Gia:N0} VNĐ), vì mẫu này {topReason}.";
            }
            else
            {
                if (wantsAlternativeTone)
                {
                    intro = $"Nếu đổi sang một phương án khác trong nhóm vừa rồi thì mình nghiêng hơn về **{top.Ten}** ({top.Gia:N0} VNĐ), vì mẫu này {topReason}.";
                }
                else
                {
                    intro = focusLabel switch
                    {
                        "cốp rộng" => $"Trong nhóm mình vừa gợi ý, nếu ưu tiên **{focusLabel}** thì mình nghiêng hơn về **{top.Ten}** ({top.Gia:N0} VNĐ), vì mẫu này {topReason}.",
                        "dễ chống chân" => $"Trong nhóm mình vừa gợi ý, nếu ưu tiên **{focusLabel}** thì mình nghiêng hơn về **{top.Ten}** ({top.Gia:N0} VNĐ), vì mẫu này {topReason}.",
                        "tiết kiệm xăng" => $"Trong nhóm mình vừa gợi ý, nếu ưu tiên **{focusLabel}** thì mình nghiêng hơn về **{top.Ten}** ({top.Gia:N0} VNĐ), vì mẫu này {topReason}.",
                        "hợp nữ" => $"Trong nhóm mình vừa gợi ý, nếu ưu tiên **{focusLabel}** thì mình nghiêng hơn về **{top.Ten}** ({top.Gia:N0} VNĐ), vì mẫu này {topReason}.",
                        "thực dụng / đi làm hằng ngày" => $"Nếu chọn trong nhóm này theo hướng **{focusLabel}** thì mình nghiêng hơn về **{top.Ten}** ({top.Gia:N0} VNĐ), vì mẫu này {topReason}.",
                        "đi học / sinh viên" => $"Nếu xét trong nhóm này theo hướng **{focusLabel}** thì mình nghiêng hơn về **{top.Ten}** ({top.Gia:N0} VNĐ), vì mẫu này {topReason}.",
                        "đi êm" => $"Trong nhóm mình vừa gợi ý, nếu ưu tiên **{focusLabel}** thì mình nghiêng hơn về **{top.Ten}** ({top.Gia:N0} VNĐ), vì mẫu này {topReason}.",
                        _ => $"Trong các mẫu vừa rồi, mình nghiêng hơn về **{top.Ten}** ({top.Gia:N0} VNĐ), vì mẫu này {topReason}."
                    };
                }
                intro = focusLabel switch
                {
                    "cốp rộng" => $"Trong nhóm mình vừa gợi ý, nếu ưu tiên **{focusLabel}** thì mình nghiêng hơn về **{top.Ten}** ({top.Gia:N0} VNĐ), vì mẫu này {topReason}.",
                    "dễ chống chân" => $"Trong nhóm mình vừa gợi ý, nếu ưu tiên **{focusLabel}** thì mình nghiêng hơn về **{top.Ten}** ({top.Gia:N0} VNĐ), vì mẫu này {topReason}.",
                    "tiết kiệm xăng" => $"Trong nhóm mình vừa gợi ý, nếu ưu tiên **{focusLabel}** thì mình nghiêng hơn về **{top.Ten}** ({top.Gia:N0} VNĐ), vì mẫu này {topReason}.",
                    "hợp nữ" => $"Trong nhóm mình vừa gợi ý, nếu ưu tiên **{focusLabel}** thì mình nghiêng hơn về **{top.Ten}** ({top.Gia:N0} VNĐ), vì mẫu này {topReason}.",
                    "thực dụng / đi làm hằng ngày" => $"Nếu chọn trong nhóm này theo hướng **{focusLabel}** thì mình nghiêng hơn về **{top.Ten}** ({top.Gia:N0} VNĐ), vì mẫu này {topReason}.",
                    "đi học / sinh viên" => $"Nếu xét trong nhóm này theo hướng **{focusLabel}** thì mình nghiêng hơn về **{top.Ten}** ({top.Gia:N0} VNĐ), vì mẫu này {topReason}.",
                    "đi êm" => $"Trong nhóm mình vừa gợi ý, nếu ưu tiên **{focusLabel}** thì mình nghiêng hơn về **{top.Ten}** ({top.Gia:N0} VNĐ), vì mẫu này {topReason}.",
                    _ => $"Trong các mẫu vừa rồi, mình nghiêng hơn về **{top.Ten}** ({top.Gia:N0} VNĐ), vì mẫu này {topReason}."
                };
            }

            var sb = new StringBuilder();
            sb.AppendLine(intro);

            if (backups.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("Các phương án phụ bạn vẫn có thể cân nhắc thêm:");

                foreach (var item in backups)
                {
                    var reason = productRecommendationService.BuildMainReason(item, intent);
                    sb.AppendLine($"- **{item.Ten}** ({item.Gia:N0} VNĐ): {reason}");
                }
            }

            return sb.ToString().Trim();
        }
        private static bool HasExclusionIntent(ParsedIntent intent)
        {
            return intent.ExcludedBrands.Any() ||
                   intent.ExcludedProducts.Any() ||
                   intent.ExcludedCategories.Any();
        }
        private async Task<List<ProductSummaryDto>> LoadBroadCandidatesForExclusionAsync()
        {
            var result = await _toolClient.GetProductsByFiltersAsync(
    brand: null,
    minPrice: null,
    maxPrice: null,
    category: null,
    take: 200);

            return result?.Items?
                .Where(x => x != null)
                .GroupBy(x => x.Id)
                .Select(g => g.First())
                .ToList()
                ?? new List<ProductSummaryDto>();
        }
        private static string BuildNoMatchReply(ParsedIntent intent)
        {
            if (intent.FilterType == PriceFilterType.MaxOnly && intent.PriceMax.HasValue)
            {
                return $"Trong nhóm mình vừa gợi ý, hiện chưa có mẫu nào thật sự nằm **dưới {intent.PriceMax.Value:N0} VNĐ**.";
            }

            if (intent.FilterType == PriceFilterType.MinOnly && intent.PriceMin.HasValue)
            {
                return $"Trong nhóm mình vừa gợi ý, hiện chưa có mẫu nào thật sự nằm **từ {intent.PriceMin.Value:N0} VNĐ trở lên**.";
            }

            if (intent.FilterType == PriceFilterType.Range &&
                intent.PriceMin.HasValue &&
                intent.PriceMax.HasValue)
            {
                return $"Trong nhóm mình vừa gợi ý, hiện chưa có mẫu nào thật sự nằm trong khoảng **{intent.PriceMin.Value:N0} - {intent.PriceMax.Value:N0} VNĐ**.";
            }

            if (intent.FilterType == PriceFilterType.Around && intent.TargetPrice.HasValue)
            {
                return $"Trong nhóm mình vừa gợi ý, hiện chưa có mẫu nào thật sự đủ sát mức **khoảng {intent.TargetPrice.Value:N0} VNĐ**.";
            }

            return "Trong nhóm mình vừa gợi ý, hiện chưa còn mẫu nào thật sự phù hợp với tiêu chí này.";
        }
        private static List<ProductSummaryDto> ApplyFollowUpSemanticOrdering(
    List<ProductSummaryDto> items,
    ParsedIntent intent,
    string normalizedMessage)
        {
            if (items == null || items.Count == 0)
                return new List<ProductSummaryDto>();

            var text = (normalizedMessage ?? string.Empty).Trim().ToLowerInvariant();
            bool prefersFemale =
    intent.PrefersFemaleStyle ||
    (!string.IsNullOrWhiteSpace(intent.Target) &&
     (intent.Target.Contains("nữ", StringComparison.OrdinalIgnoreCase) ||
      intent.Target.Contains("nu", StringComparison.OrdinalIgnoreCase)));

            if (prefersFemale || text.Contains("hop nu") || text.Contains("cho nu"))
            {
                return items
                    .OrderByDescending(x => LooksLikeFemaleFriendly(x))
                    .ThenBy(x => x.Gia)
                    .ToList();
            }

            if (intent.ForWork || text.Contains("di lam"))
            {
                return items
                    .OrderByDescending(x => LooksLikeWorkFriendly(x))
                    .ThenBy(x => x.Gia)
                    .ToList();
            }

            if (intent.ForSchool || text.Contains("di hoc"))
            {
                return items
                    .OrderByDescending(x => LooksLikeSchoolFriendly(x))
                    .ThenBy(x => x.Gia)
                    .ToList();
            }
            if (intent.WantsLargeStorage || text.Contains("cop rong"))
            {
                return items
                    .OrderByDescending(x => LooksLikeLargeStorage(x))
                    .ThenBy(x => x.Gia)
                    .ToList();
            }

            if (intent.WantsFuelSaving || text.Contains("tiet kiem xang"))
            {
                return items
                    .OrderByDescending(x => LooksLikeFuelSaving(x))
                    .ThenBy(x => x.Gia)
                    .ToList();
            }

            if (intent.NeedsLowSeat || intent.WantsEasyControl || text.Contains("de chong chan"))
            {
                return items
                    .OrderByDescending(x => LooksLikeLowSeat(x))
                    .ThenBy(x => x.Gia)
                    .ToList();
            }
            if (text.Contains("manh hon") ||
    text.Contains("khoe hon") ||
    text.Contains("may khoe") ||
    text.Contains("may manh") ||
    text.Contains("boc hon") ||
    text.Contains("chay boc"))
            {
                return items
                    .OrderByDescending(GetEngineStrengthScore)
                    .ThenByDescending(x => x.Gia)
                    .ThenByDescending(x => x.SoLuong)
                    .ToList();
            }

            return items;
        }
        private static bool LooksLikeLargeStorage(ProductSummaryDto product)
        {
            var name = (product.Ten ?? string.Empty).ToLowerInvariant();
            return name.Contains("latte") || name.Contains("lead") || name.Contains("freego") || name.Contains("air blade");
        }

        private static bool LooksLikeFuelSaving(ProductSummaryDto product)
        {
            var name = (product.Ten ?? string.Empty).ToLowerInvariant();
            return name.Contains("vision") || name.Contains("wave") || name.Contains("future") || name.Contains("sirius");
        }

        private static bool LooksLikeLowSeat(ProductSummaryDto product)
        {
            var name = (product.Ten ?? string.Empty).ToLowerInvariant();
            return name.Contains("vision") || name.Contains("janus") || name.Contains("zip") || name.Contains("latte");
        }
        private static bool LooksLikeFemaleFriendly(ProductSummaryDto product)
        {
            var name = (product.Ten ?? string.Empty).ToLowerInvariant();
            return name.Contains("vision") ||
                   name.Contains("latte") ||
                   name.Contains("janus") ||
                   name.Contains("zip") ||
                   name.Contains("lead");
        }

        private static bool LooksLikeWorkFriendly(ProductSummaryDto product)
        {
            var name = (product.Ten ?? string.Empty).ToLowerInvariant();
            return name.Contains("vision") ||
                   name.Contains("future") ||
                   name.Contains("wave") ||
                   name.Contains("air blade") ||
                   name.Contains("freego");
        }

        private static bool LooksLikeSchoolFriendly(ProductSummaryDto product)
        {
            var name = (product.Ten ?? string.Empty).ToLowerInvariant();
            return name.Contains("vision") ||
                   name.Contains("janus") ||
                   name.Contains("zip") ||
                   name.Contains("sirius") ||
                   name.Contains("wave");
        }
        private static string BuildPickBestReasonByFeature(ProductSummaryDto product, string feature)
        {
            var name = (product.Ten ?? string.Empty).ToLowerInvariant();
            var category = (product.Loai ?? string.Empty).ToLowerInvariant();

            if (feature == "fuel_saving")
            {
                if (name.Contains("wave") || name.Contains("sirius") || name.Contains("future") || name.Contains("jupiter"))
                    return $"{product.Ten} hợp hơn nếu ưu tiên tiết kiệm xăng vì là nhóm xe số phổ thông, máy nhỏ, chi phí vận hành thấp và dễ dùng hằng ngày";

                if (name.Contains("vision") || name.Contains("address") || name.Contains("freego") || name.Contains("janus"))
                    return $"{product.Ten} hợp hơn nếu ưu tiên tiết kiệm xăng vì xe khá gọn, dung tích vừa phải, phù hợp đi phố và chi phí sử dụng dễ chịu";

                return $"{product.Ten} hợp hơn nếu ưu tiên tiết kiệm xăng vì chi phí sử dụng tương đối dễ chịu trong nhóm vừa gợi ý";
            }

            if (feature == "durability")
            {
                if (name.Contains("honda"))
                    return $"{product.Ten} hợp hơn nếu ưu tiên độ bền vì Honda phổ biến, dễ bảo dưỡng và phụ tùng dễ tìm";

                if (name.Contains("wave") || name.Contains("future") || name.Contains("sirius") || name.Contains("jupiter") || name.Contains("smash"))
                    return $"{product.Ten} hợp hơn nếu ưu tiên độ bền vì thuộc nhóm xe phổ thông, kết cấu đơn giản, dễ sửa và dễ bảo dưỡng";

                return $"{product.Ten} hợp hơn nếu ưu tiên độ bền vì mẫu này khá thực dụng, dễ dùng lâu dài và chi phí bảo dưỡng không quá cao";
            }

            return $"{product.Ten} đang cân bằng tốt giữa giá, độ dễ dùng và nhu cầu hằng ngày";
        }
        private static List<string> BuildFollowUpSourceNames(
    CustomerPreferenceProfile profile,
    string normalizedMessage,
    ParsedIntent intent)
        {
            var text = NormalizeText(normalizedMessage);

            bool wantsAlternative =
                text.Contains("mau khac") ||
                text.Contains("xe khac") ||
                text.Contains("con khac") ||
                text.Contains("khac di") ||
                text.Contains("doi mau") ||
                text.Contains("goi y khac") ||
                text.Contains("tu van lai") ||
                text.Contains("loc lai");

            bool isPickBest =
                string.Equals(intent.FollowUpType, "pick_best", StringComparison.OrdinalIgnoreCase);

            var names = new List<string>();

            if (wantsAlternative)
            {
                if (profile.CurrentRecommendedProducts?.Count > 0)
                    names.AddRange(profile.CurrentRecommendedProducts);
                else if (profile.LastRecommendedProducts?.Count > 0)
                    names.AddRange(profile.LastRecommendedProducts);
                else if (profile.BaseRecommendedProducts?.Count > 0)
                    names.AddRange(profile.BaseRecommendedProducts);
            }
            else
            {
                if (profile.CurrentRecommendedProducts?.Count > 0)
                    names.AddRange(profile.CurrentRecommendedProducts);
                else if (profile.LastRecommendedProducts?.Count > 0)
                    names.AddRange(profile.LastRecommendedProducts);
                else if (profile.BaseRecommendedProducts?.Count > 0)
                    names.AddRange(profile.BaseRecommendedProducts);
            }

            if (names.Count == 0 && profile.LastMentionedProducts?.Count > 0)
                names.AddRange(profile.LastMentionedProducts);

            if (names.Count == 0 && profile.LastComparedProducts?.Count > 0 && isPickBest)
                names.AddRange(profile.LastComparedProducts);

            return names
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static bool LooksLikeVagueProductReference(string message)
        {
            var text = NormalizeText(message);
            return text.Contains("xe nay") ||
                   text.Contains("mau nay") ||
                   text.Contains("con nay") ||
                   text.Contains("chiec nay") ||
                   text.Contains("cai nay");
        }

        private static string BuildAmbiguousProductReferenceReply(IReadOnlyList<string> sourceNames)
        {
            var names = sourceNames
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(3)
                .ToList();

            if (names.Count == 0)
                return "Bạn đang muốn hỏi mẫu nào trong danh sách vừa gợi ý? Bạn nhắc lại tên xe giúp mình nhé.";

            if (names.Count == 1)
                return $"Bạn đang muốn hỏi **{names[0]}** đúng không? Bạn có thể hỏi giá, tồn kho hoặc chi tiết mẫu này nhé.";

            return $"Bạn đang muốn hỏi {string.Join(" hay ", names.Select(x => $"**{x}**"))}? Bạn nói rõ tên mẫu để mình trả lời chính xác hơn nhé.";
        }
        private static bool IsSameCategory(string? actualCategory, string requestedCategory)
        {
            var actual = NormalizeCategory(actualCategory);
            var requested = NormalizeCategory(requestedCategory);

            return !string.IsNullOrWhiteSpace(actual) &&
                   string.Equals(actual, requested, StringComparison.OrdinalIgnoreCase);
        }

        private static string NormalizeCategory(string? category)
        {
            var text = NormalizeText(category);

            if (text.Contains("tay ga") || text.Contains("xe ga") || text == "ga")
                return "xe ga";

            if (text.Contains("xe so") || text == "so")
                return "xe so";

            if (text.Contains("con tay") || text.Contains("xe con"))
                return "con tay";

            return text;
        }
        private static bool LooksLikeCheaperQuestion(string text)
        {
            text = NormalizeText(text);

            return text.Contains("re hon") ||
                   text.Contains("xe nao re hon") ||
                   text.Contains("mau nao re hon") ||
                   text.Contains("con nao re hon") ||
                   text.Contains("gia re hon") ||
                   text.Contains("mem hon") ||
                   text.Contains("gia thap hon") ||
                   text.Contains("it tien hon") ||
                   text.Contains("tiet kiem hon");
        }

        private static bool LooksLikeMoreExpensiveQuestion(string text)
        {
            text = NormalizeText(text);

            return text.Contains("dat hon") ||
       text.Contains("xe nao dat hon") ||
       text.Contains("mau nao dat hon") ||
       text.Contains("cao hon") ||
       text.Contains("gia cao hon") ||
       text.Contains("nhinh hon") ||
       text.Contains("xin hon") ||
       text.Contains("cao cap hon") ||
       text.Contains("nang cap hon") ||
       text.Contains("len doi hon");
        }
        private static string NormalizeText(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return string.Empty;

            return value.Trim().ToLowerInvariant()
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
        private async Task<ChatResponse?> HandleRankCurrentListAsync(
    string conversationId,
    string normalizedMessage,
    ParsedIntent intent,
    CustomerPreferenceProfile profile)
        {
            var sourceNames = GetCurrentRecommendationNames(profile);

            if (sourceNames.Count == 0)
            {
                return new ChatResponse
                {
                    Success = true,
                    ConversationId = conversationId,
                    UsedAI = false,
                    Reply = "Mình chưa có danh sách xe nào để chọn. Bạn hãy hỏi tư vấn trước, ví dụ: tư vấn xe nữ khoảng 30 triệu."
                };
            }

            var products = new List<ProductSummaryDto>();

            foreach (var name in sourceNames)
            {
                var result = await _toolClient.SearchProductsAsync(name, 3);
                var product = result?.Items?
                    .Where(x => x != null)
                    .OrderByDescending(x => string.Equals(x.Ten, name, StringComparison.OrdinalIgnoreCase))
                    .ThenByDescending(x => x.SoLuong)
                    .FirstOrDefault();

                if (product != null && !products.Any(x => x.Id == product.Id))
                    products.Add(product);
            }

            if (products.Count == 0)
            {
                return new ChatResponse
                {
                    Success = true,
                    ConversationId = conversationId,
                    UsedAI = false,
                    Reply = "Mình chưa lấy lại được thông tin các xe vừa gợi ý. Bạn thử hỏi lại danh sách tư vấn giúp mình nhé."
                };
            }

            var rankingType = intent.ProductRankingType;
            if (string.IsNullOrWhiteSpace(rankingType))
                rankingType = ResolveRankingTypeForFollowUp(normalizedMessage);

            var selected = PickRankedProduct(products, rankingType);

            var reason = BuildRankedProductReason(selected, rankingType, products);

            return new ChatResponse
            {
                Success = true,
                ConversationId = conversationId,
                UsedAI = false,
                UsedTool = ToolNames.SearchProducts,
                Reply = reason,
                Products = new List<ChatProductCard>
        {
            ChatProductCardMapper.Map(selected)
        }
            };
        }
        private static List<string> GetCurrentRecommendationNames(CustomerPreferenceProfile profile)
        {
            var result = new List<string>();

            if (profile.CurrentRecommendedProducts?.Count > 0)
                result.AddRange(profile.CurrentRecommendedProducts);

            if (result.Count == 0 && profile.LastRecommendedProducts?.Count > 0)
                result.AddRange(profile.LastRecommendedProducts);

            if (result.Count == 0 && profile.BaseRecommendedProducts?.Count > 0)
                result.AddRange(profile.BaseRecommendedProducts);

            if (result.Count == 0 && profile.LastComparedProducts?.Count > 0)
                result.AddRange(profile.LastComparedProducts);

            return result
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static string ResolveRankingTypeForFollowUp(string message)
        {
            var text = NormalizeText(message);

            if (text.Contains("re"))
                return "cheapest";

            if (text.Contains("tiet kiem xang") ||
                text.Contains("hao xang it") ||
                text.Contains("it hao xang"))
                return "fuel_saving";

            if (text.Contains("de di") ||
                text.Contains("de chong chan") ||
                text.Contains("de kiem soat"))
                return "easy_control";

            if (text.Contains("may khoe") ||
     text.Contains("dong co khoe") ||
     text.Contains("khoe nhat") ||
     text.Contains("khoe hon") ||
     text.Contains("manh hon") ||
     text.Contains("may manh") ||
     text.Contains("boc hon") ||
     text.Contains("chay boc"))
                return "engine_strength";

            return "best_fit";
        }

        private static ProductSummaryDto PickRankedProduct(
            List<ProductSummaryDto> products,
            string rankingType)
        {
            return rankingType switch
            {
                "cheapest" => products
                    .OrderBy(x => x.Gia)
                    .First(),

                "fuel_saving" => products
                    .OrderByDescending(GetFuelSavingScore)
                    .ThenBy(x => x.Gia)
                    .First(),

                "easy_control" => products
                    .OrderByDescending(GetEasyControlScore)
                    .ThenBy(x => x.Gia)
                    .First(),

                "engine_strength" => products
                    .OrderByDescending(GetEngineStrengthScore)
                    .ThenByDescending(x => x.Gia)
                    .First(),

                _ => products
                    .OrderByDescending(GetBestFitScore)
                    .ThenBy(x => x.Gia)
                    .First()
            };
        }

        private static int GetFuelSavingScore(ProductSummaryDto product)
        {
            var name = NormalizeText(product.Ten);
            var type = NormalizeText(product.Loai);

            int score = 0;

            if (name.Contains("vision")) score += 40;
            if (name.Contains("wave")) score += 38;
            if (name.Contains("future")) score += 35;
            if (name.Contains("sirius")) score += 35;
            if (name.Contains("jupiter")) score += 28;
            if (name.Contains("latte")) score += 22;

            if (type.Contains("xe so")) score += 16;
            if (type.Contains("tay ga")) score += 6;

            return score;
        }

        private static int GetEasyControlScore(ProductSummaryDto product)
        {
            var name = NormalizeText(product.Ten);
            var type = NormalizeText(product.Loai);

            int score = 0;

            if (name.Contains("vision")) score += 45;
            if (name.Contains("latte")) score += 38;
            if (name.Contains("zip")) score += 36;
            if (name.Contains("janus")) score += 36;
            if (name.Contains("grande")) score += 30;
            if (name.Contains("attila")) score += 28;

            if (type.Contains("tay ga")) score += 14;

            if (name.Contains("winner") || name.Contains("exciter") || name.Contains("husky"))
                score -= 30;

            return score;
        }

        private static int GetEngineStrengthScore(ProductSummaryDto product)
        {
            var name = NormalizeText(product.Ten);
            int score = 0;

            if (product.CC.HasValue)
                score += product.CC.Value;

            if (name.Contains("winner")) score += 40;
            if (name.Contains("exciter")) score += 40;
            if (name.Contains("air blade")) score += 25;
            if (name.Contains("sh")) score += 35;
            if (name.Contains("pcx")) score += 25;

            return score;
        }

        private static int GetBestFitScore(ProductSummaryDto product)
        {
            var name = NormalizeText(product.Ten);
            int score = 0;

            if (name.Contains("vision")) score += 35;
            if (name.Contains("air blade")) score += 30;
            if (name.Contains("future")) score += 28;
            if (name.Contains("latte")) score += 26;
            if (name.Contains("freego")) score += 24;

            if (product.SoLuong > 0)
                score += 10;

            if (product.Gia <= 35_000_000)
                score += 8;

            return score;
        }

        private static string BuildRankedProductReason(
            ProductSummaryDto selected,
            string rankingType,
            List<ProductSummaryDto> products)
        {
            return rankingType switch
            {
                "cheapest" =>
                    $"Trong các mẫu mình vừa gợi ý, **{selected.Ten}** là mẫu rẻ nhất, giá khoảng **{selected.Gia:N0} VNĐ**.\n\nMẫu này phù hợp nếu bạn muốn ưu tiên tiết kiệm chi phí.",

                "fuel_saving" =>
                    $"Nếu xét theo hướng tiết kiệm xăng trong các mẫu vừa gợi ý, mình nghiêng về **{selected.Ten}**.\n\nMẫu này đáng cân nhắc nếu bạn muốn giảm chi phí sử dụng hằng ngày.",

                "easy_control" =>
                    $"Nếu ưu tiên dễ đi, dễ kiểm soát trong các mẫu vừa gợi ý, mình chọn **{selected.Ten}**.\n\nMẫu này hợp hơn nếu bạn cần xe nhẹ nhàng, dễ dùng khi đi phố.",

                "engine_strength" =>
                    $"Nếu ưu tiên máy khỏe hơn trong các mẫu vừa gợi ý, mình nghiêng về **{selected.Ten}**.\n\nMẫu này phù hợp hơn nếu bạn muốn cảm giác chạy mạnh và chắc hơn.",

                _ =>
                    $"Nếu phải chọn một mẫu phù hợp nhất trong các xe vừa gợi ý, mình sẽ chọn **{selected.Ten}**.\n\nMẫu này cân bằng tốt hơn giữa giá, nhu cầu sử dụng và độ dễ chọn."
            };
        }
        private static bool LooksLikePowerQuestion(string message)
        {
            var text = NormalizeText(message);

            return
                text.Contains("manh hon") ||
                text.Contains("khoe hon") ||
                text.Contains("may khoe") ||
                text.Contains("may manh") ||
                text.Contains("boc hon") ||
                text.Contains("chay boc") ||
                text.Contains("dong co khoe");
        }
    }

}
