using Chatbot.API.Helpers;
using Chatbot.API.Models.Intent;
using Chatbot.API.Models.ToolApi;
using Chatbot.API.Services.Interfaces;
using System.Text.RegularExpressions;
using static Chatbot.API.Models.Intent.ParsedIntent;

namespace Chatbot.API.Services.Conversation
{
    public class FlowDecisionService : IFlowDecisionService
    {
        public FlowRoutingResult ResolveFinalRouting(
            string normalizedMessage,
            ParsedIntent effectiveIntent,
            CustomerPreferenceProfile conversationProfile,
            RecommendationContextDecision contextDecision,
            FlowRoutingResult baseRouting)
        {

            var routing = baseRouting ?? new FlowRoutingResult();
            var text = (normalizedMessage ?? string.Empty).Trim();

            if (conversationProfile?.HasPendingOrderLookup == true)
            {
                routing.FlowType = ChatFlowType.OrderLookup;
                routing.ShouldUseDeterministicFlow = true;
                routing.ShouldUseAiFallback = false;
                routing.ShouldUseRag = false;
                routing.Reason = "Forced by pending order lookup state";
                return routing;
            }
            if ((string.Equals(conversationProfile?.ActiveFlow, ChatFlowType.OrderLookup, StringComparison.OrdinalIgnoreCase) ||
                 conversationProfile?.LastResolvedOrderId.HasValue == true ||
                 conversationProfile?.HasPendingOrderLookup == true) &&
                IsOrderReferenceFollowUp(text))
            {
                routing.FlowType = ChatFlowType.OrderLookup;
                routing.ShouldUseDeterministicFlow = true;
                routing.ShouldUseAiFallback = false;
                routing.ShouldUseRag = false;
                routing.Reason = "Forced by active order lookup follow-up";
                return routing;
            }
            if (LooksLikePolicyQuestion(text, effectiveIntent))
            {
                routing.FlowType = ChatFlowType.RagPolicy;
                routing.ShouldUseDeterministicFlow = true;
                routing.ShouldUseAiFallback = false;
                routing.ShouldUseRag = true;
                routing.Reason = "Forced by policy/FAQ question";
                return routing;
            }
            bool hasRecommendationContext = HasRecommendationContext(conversationProfile);
            bool hasCompareContext = HasCompareContext(conversationProfile);

            ResolveOrdinalProductsIfNeeded(
                effectiveIntent,
                conversationProfile,
                normalizedMessage);

            bool hasLookupContext = HasLookupContext(conversationProfile);
            if ((hasCompareContext || hasRecommendationContext) &&
    LooksLikeAlternativeRecommendationRequest(text))
            {
                if (hasCompareContext)
                {
                    PrepareAlternativeRecommendationIntent(effectiveIntent, conversationProfile);
                }

                effectiveIntent.IntentType = "refine";
                effectiveIntent.RouteFlow = ChatFlowType.Refinement;
                effectiveIntent.IsFollowUp = true;
                effectiveIntent.FollowUpType = "change_product";
                effectiveIntent.HasNarrowRefinementSignal = true;
                effectiveIntent.IsDirectCompare = false;
                effectiveIntent.IsProductRankingQuery = false;
                effectiveIntent.ProductRankingType = null;
                effectiveIntent.IsProductSearch = false;
                effectiveIntent.IsDirectProductLookup = false;
                effectiveIntent.IsOpenRecommendation = false;
                effectiveIntent.LookupField = null;
                effectiveIntent.LookupTargetType = null;
                effectiveIntent.ComparisonFeature = "price";

                routing.FlowType = ChatFlowType.Refinement;
                routing.ShouldUseDeterministicFlow = true;
                routing.ShouldUseAiFallback = false;
                routing.ShouldUseRag = false;
                routing.Reason = "Alternative relative-price option from current context";
                return routing;
            }
            if (hasRecommendationContext &&
     !LooksLikeAlternativeRecommendationRequest(text) &&
     LooksLikeRankingFromCurrentRecommendationList(text))
            {
                effectiveIntent.IntentType = "followup";
                effectiveIntent.RouteFlow = ChatFlowType.RecommendationFollowUp;
                effectiveIntent.IsFollowUp = true;
                effectiveIntent.FollowUpType = "rank_current_list";
                effectiveIntent.IsProductRankingQuery = true;
                effectiveIntent.ProductRankingType = ResolveRankingType(text);

                effectiveIntent.IsDirectCompare = false;
                effectiveIntent.IsDirectProductLookup = false;
                effectiveIntent.IsProductSearch = false;
                effectiveIntent.IsOpenRecommendation = false;
                effectiveIntent.LookupField = null;
                effectiveIntent.LookupTargetType = null;

                routing.FlowType = ChatFlowType.RecommendationFollowUp;
                routing.ShouldUseDeterministicFlow = true;
                routing.ShouldUseAiFallback = false;
                routing.ShouldUseRag = false;
                routing.Reason = "Rank product from current recommendation list";

                return routing;
            }
            if (LooksLikeSpecificProductConsultRequest(text, effectiveIntent))
            {
                effectiveIntent.IntentType = "product_lookup";
                effectiveIntent.RouteFlow = ChatFlowType.ProductLookup;
                effectiveIntent.IsDirectProductLookup = true;
                effectiveIntent.IsOpenRecommendation = false;
                effectiveIntent.IsProductSearch = false;
                effectiveIntent.IsFollowUp = false;
                effectiveIntent.LookupField = "detail";
                effectiveIntent.LookupTargetType = "product";

                routing.FlowType = ChatFlowType.ProductLookup;
                routing.ShouldUseDeterministicFlow = true;
                routing.ShouldUseAiFallback = false;
                routing.ShouldUseRag = false;
                routing.Reason = "Specific product consult request";
                return routing;
            }
            if (LooksLikeSemanticRecommendationRequest(text, effectiveIntent))
            {
                effectiveIntent.IntentType = "recommend";
                effectiveIntent.RouteFlow = ChatFlowType.Recommendation;
                effectiveIntent.IsOpenRecommendation = true;
                effectiveIntent.IsFollowUp = false;
                effectiveIntent.IsProductSearch = false;
                effectiveIntent.IsDirectProductLookup = false;
                effectiveIntent.LookupField = null;
                effectiveIntent.LookupTargetType = null;

                routing.FlowType = ChatFlowType.Recommendation;
                routing.ShouldUseDeterministicFlow = true;
                routing.ShouldUseAiFallback = false;
                routing.ShouldUseRag = false;
                routing.Reason = "Semantic recommendation phrase";
                return routing;
            }

            if (hasRecommendationContext && LooksLikeVagueRecommendationProductReference(text))
            {
                effectiveIntent.IntentType = "followup";
                effectiveIntent.RouteFlow = ChatFlowType.RecommendationFollowUp;
                effectiveIntent.IsFollowUp = true;
                effectiveIntent.FollowUpType = "recommendation_product_reference";
                effectiveIntent.IsDirectProductLookup = false;
                effectiveIntent.LookupField = null;

                routing.FlowType = ChatFlowType.RecommendationFollowUp;
                routing.ShouldUseDeterministicFlow = true;
                routing.ShouldUseAiFallback = false;
                routing.ShouldUseRag = false;
                routing.Reason = "Vague product reference from active recommendation context";
                return routing;
            }

            if (hasLookupContext && !hasRecommendationContext && IsLookupReferenceFollowUp(text))
            {
                effectiveIntent.IntentType = "product_lookup";
                effectiveIntent.RouteFlow = ChatFlowType.ProductLookup;
                effectiveIntent.IsDirectProductLookup = true;
                effectiveIntent.IsFollowUp = true;

                routing.FlowType = ChatFlowType.ProductLookup;
                routing.ShouldUseDeterministicFlow = true;
                routing.ShouldUseAiFallback = false;
                routing.ShouldUseRag = false;
                routing.Reason = "Lookup reference follow-up from product context";
                return routing;
            }
            if (LooksLikeOrdinalCompareRequest(text) &&
    effectiveIntent.MentionedProducts != null &&
    effectiveIntent.MentionedProducts.Count >= 2)
            {
                effectiveIntent.IntentType = "compare";
                effectiveIntent.RouteFlow = ChatFlowType.Compare;
                effectiveIntent.IsDirectCompare = true;
                effectiveIntent.IsFollowUp = true;
                effectiveIntent.FollowUpType = "compare";
                effectiveIntent.IsProductSearch = false;
                effectiveIntent.IsDirectProductLookup = false;
                effectiveIntent.LookupField = null;

                routing.FlowType = ChatFlowType.Compare;
                routing.ShouldUseDeterministicFlow = true;
                routing.ShouldUseAiFallback = false;
                routing.ShouldUseRag = false;
                routing.Reason = "Ordinal compare request from active recommendation list";
                return routing;
            }
            if (hasRecommendationContext &&
    !hasCompareContext &&
    LooksLikeRecommendationDecisionQuestion(text))
            {
                effectiveIntent.IntentType = "recommend";
                effectiveIntent.RouteFlow = ChatFlowType.RecommendationFollowUp;
                effectiveIntent.IsFollowUp = true;
                effectiveIntent.FollowUpType = "pick_best";
                effectiveIntent.KeepConstraints = true;
                effectiveIntent.IsDirectCompare = false;
                effectiveIntent.IsDirectProductLookup = false;
                effectiveIntent.IsProductSearch = false;
                effectiveIntent.LookupField = null;

                routing.FlowType = ChatFlowType.RecommendationFollowUp;
                routing.ShouldUseDeterministicFlow = true;
                routing.ShouldUseAiFallback = false;
                routing.ShouldUseRag = false;
                routing.Reason = "Pick best from active recommendation context by decision question";
                return routing;
            }
            if (LooksLikeCompareWithOneExplicitProduct(text, effectiveIntent, conversationProfile))
            {
                effectiveIntent.IntentType = "compare";
                effectiveIntent.RouteFlow = ChatFlowType.Compare;
                effectiveIntent.IsDirectCompare = true;
                effectiveIntent.IsOpenRecommendation = false;
                effectiveIntent.IsFollowUp = true;
                effectiveIntent.FollowUpType = "compare_with_context";
                effectiveIntent.IsDirectProductLookup = false;
                effectiveIntent.IsProductSearch = false;
                effectiveIntent.LookupField = null;

                routing.FlowType = ChatFlowType.Compare;
                routing.ShouldUseDeterministicFlow = true;
                routing.ShouldUseAiFallback = false;
                routing.ShouldUseRag = false;
                routing.Reason = "Compare one explicit product with last lookup context";
                return routing;
            }
            if (LooksLikeExplicitProductLookupOverride(text, effectiveIntent))
            {
                effectiveIntent.IntentType = "product_lookup";
                effectiveIntent.RouteFlow = ChatFlowType.ProductLookup;
                effectiveIntent.IsDirectProductLookup = true;
                effectiveIntent.IsFollowUp = false;
                effectiveIntent.FollowUpType = null;
                effectiveIntent.IsOpenRecommendation = false;
                effectiveIntent.IsProductSearch = false;

                routing.FlowType = ChatFlowType.ProductLookup;
                routing.ShouldUseDeterministicFlow = true;
                routing.ShouldUseAiFallback = false;
                routing.ShouldUseRag = false;
                routing.Reason = "Explicit product lookup overrides recommendation context";
                return routing;
            }
            bool hasCandidateProducts =
     conversationProfile?.CurrentRecommendedProducts?.Count >= 2
     || conversationProfile?.LastRecommendedProducts?.Count >= 2
     || conversationProfile?.BaseRecommendedProducts?.Count >= 2
     || conversationProfile?.LastMentionedProducts?.Count >= 2;
            bool isWhichVehicleCompareQuestion =
                ContainsAny(text,
                    "xe nao",
                    "mau nao",
                    "con nao",
                    "cai nao");

            bool asksRelativeComparison =
                (
                    effectiveIntent.ComparisonFeature != null
                    || ContainsAny(text,
                        "xe nao dep hon",
                        "mau nao dep hon",
                        "con nao dep hon",
                        "cai nao dep hon",
                        "dep hon",
                        "manh hon",
                        "tot hon",
                        "on hon",
                        "de di hon",
                        "tiet kiem xang hon",
                        "it hao xang hon")
                    || (isWhichVehicleCompareQuestion && text.Contains("tiet kiem hon"))
                )
                && !LooksLikeAlternativeRecommendationRequest(text);

            bool shouldEscalateToCompare =
     hasCandidateProducts
     && asksRelativeComparison
     && !LooksLikeAlternativeRecommendationRequest(text);

            if (shouldEscalateToCompare)
            {
                effectiveIntent.IntentType = "compare";
                effectiveIntent.RouteFlow = ChatFlowType.Compare;
                effectiveIntent.IsDirectCompare = true;
                effectiveIntent.IsFollowUp = true;
                effectiveIntent.FollowUpType = "compare_feature";

                routing.FlowType = ChatFlowType.Compare;
                routing.ShouldUseDeterministicFlow = true;
                routing.ShouldUseAiFallback = false;
                routing.ShouldUseRag = false;
                routing.Reason = "Escalated soft preference into compare flow";

                return routing;
            }
            if (ShouldForceSoftRecommendationRefinement(
        text,
        effectiveIntent,
        conversationProfile,
        hasRecommendationContext,
        hasCompareContext))
            {
                effectiveIntent.IntentType = "refine";
                effectiveIntent.RouteFlow = ChatFlowType.Refinement;
                effectiveIntent.IsFollowUp = true;
                effectiveIntent.FollowUpType = "soft_preference";
                effectiveIntent.KeepConstraints = true;
                effectiveIntent.HasNarrowRefinementSignal = true;

                effectiveIntent.IsDirectProductLookup = false;
                effectiveIntent.IsProductSearch = false;
                effectiveIntent.IsOpenRecommendation = false;
                effectiveIntent.LookupField = null;

                routing.FlowType = ChatFlowType.Refinement;
                routing.ShouldUseDeterministicFlow = true;
                routing.ShouldUseAiFallback = false;
                routing.ShouldUseRag = false;
                routing.Reason = "Soft preference refinement from active recommendation context";
                return routing;
            }
            Console.WriteLine(
    $"[FLOW DECISION INPUT] Text={text} | IntentType={effectiveIntent.IntentType} | RouteFlow={effectiveIntent.RouteFlow} | FollowUpType={effectiveIntent.FollowUpType} | " +
    $"HasCompareContext={hasCompareContext} | " +
    $"ExcludedBrands={string.Join(",", effectiveIntent.ExcludedBrands)} | " +
    $"ExcludedProducts={string.Join(",", effectiveIntent.ExcludedProducts)} | " +
    $"MentionedProducts={string.Join(",", effectiveIntent.MentionedProducts)}");
            if (string.Equals(effectiveIntent.FollowUpType, "pick_best", StringComparison.OrdinalIgnoreCase))
            {
                if (hasCompareContext &&
     conversationProfile?.LastComparedProducts != null &&
     conversationProfile.LastComparedProducts.Count >= 2)
                {
                    effectiveIntent.MentionedProducts = conversationProfile.LastComparedProducts
                        .Where(x => !string.IsNullOrWhiteSpace(x))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Take(2)
                        .ToList();

                    effectiveIntent.IntentType = "compare";
                    effectiveIntent.RouteFlow = ChatFlowType.Compare;
                    effectiveIntent.IsDirectCompare = true;
                    effectiveIntent.IsFollowUp = true;
                    effectiveIntent.FollowUpType = "compare_feature";
                    effectiveIntent.ComparisonFeature ??= "decision";
                    effectiveIntent.IsOpenRecommendation = false;
                    effectiveIntent.IsDirectProductLookup = false;
                    effectiveIntent.LookupField = null;

                    routing.FlowType = ChatFlowType.Compare;
                    routing.ShouldUseDeterministicFlow = true;
                    routing.ShouldUseAiFallback = false;
                    routing.ShouldUseRag = false;
                    routing.Reason = "Pick best from active compare context";
                    return routing;
                }

                bool hasAnyRecommendationContext =
                    hasRecommendationContext ||
                    (conversationProfile?.CurrentRecommendedProducts?.Count > 0) ||
                    (conversationProfile?.BaseRecommendedProducts?.Count > 0) ||
                    (conversationProfile?.LastRecommendedProducts?.Count > 0) ||
                    (conversationProfile?.LastMentionedProducts?.Count > 0);

                if (hasAnyRecommendationContext)
                {
                    routing.FlowType = ChatFlowType.RecommendationFollowUp;
                    routing.ShouldUseDeterministicFlow = true;
                    routing.ShouldUseAiFallback = false;
                    routing.ShouldUseRag = false;
                    routing.Reason = "Pick best from active recommendation context";
                    return routing;
                }

                routing.FlowType = ChatFlowType.Unknown;
                routing.ShouldUseDeterministicFlow = false;
                routing.ShouldUseAiFallback = false;
                routing.ShouldUseRag = false;
                routing.Reason = "Pick best requested but no active context";
                return routing;
            }
            if (hasRecommendationContext &&
    LooksLikeCompareFeatureWithinRecommendation(text, effectiveIntent))
            {
                effectiveIntent.IntentType = "recommend";
                effectiveIntent.RouteFlow = ChatFlowType.RecommendationFollowUp;
                effectiveIntent.IsFollowUp = true;
                effectiveIntent.FollowUpType = "pick_best";
                effectiveIntent.KeepConstraints = true;
                effectiveIntent.ExcludePreviousProducts = false;
                effectiveIntent.HasNarrowRefinementSignal = true;
                effectiveIntent.IsDirectCompare = false;
                effectiveIntent.IsOpenRecommendation = false;

                routing.FlowType = ChatFlowType.RecommendationFollowUp;
                routing.ShouldUseDeterministicFlow = true;
                routing.ShouldUseAiFallback = false;
                routing.ShouldUseRag = false;
                routing.Reason = "Pick best by feature within current recommendation list";
                return routing;
            }
            if (IsProductCategoryQuestion(text, effectiveIntent))
            {
                effectiveIntent.IntentType = "product_lookup";
                effectiveIntent.IsDirectProductLookup = true;
                effectiveIntent.IsDirectCompare = false;
                effectiveIntent.LookupField = "category";

                return RouteTo(
                    ChatFlowType.ProductLookup,
                    "Forced by product category question before follow-up rerank");
            }
            if (ShouldRouteToRagPolicy(effectiveIntent, text))
            {
                routing.FlowType = ChatFlowType.RagPolicy;
                routing.ShouldUseDeterministicFlow = true;
                routing.ShouldUseAiFallback = false;
                routing.ShouldUseRag = true;
                routing.Reason = "Forced by policy/FAQ intent before recommendation follow-up";
                return routing;
            }
            if (string.Equals(effectiveIntent.FollowUpType, "rerank_previous_list", StringComparison.OrdinalIgnoreCase))
            {
                effectiveIntent.IntentType = "refine";
                effectiveIntent.RouteFlow = ChatFlowType.Refinement;
                effectiveIntent.IsFollowUp = true;
                effectiveIntent.IsDirectCompare = false;
                effectiveIntent.IsOpenRecommendation = false;
                effectiveIntent.KeepConstraints = true;
                effectiveIntent.ExcludePreviousProducts = true;
                effectiveIntent.HasNarrowRefinementSignal = true;

                routing.FlowType = ChatFlowType.Refinement;
                routing.ShouldUseDeterministicFlow = true;
                routing.ShouldUseAiFallback = false;
                routing.ShouldUseRag = false;
                routing.Reason = "Retry recommendation while keeping active constraints";

                return routing;
            }
            if (string.Equals(effectiveIntent.FollowUpType, "restart_recommendation", StringComparison.OrdinalIgnoreCase))
            {
                effectiveIntent.IntentType = "recommend";
                effectiveIntent.RouteFlow = ChatFlowType.Recommendation;
                effectiveIntent.IsFollowUp = false;
                effectiveIntent.IsDirectCompare = false;
                effectiveIntent.IsOpenRecommendation = true;

                routing.FlowType = ChatFlowType.Recommendation;
                routing.ShouldUseDeterministicFlow = true;
                routing.ShouldUseAiFallback = false;
                routing.ShouldUseRag = true;
                routing.Reason = "Restart recommendation after full profile reset";
                return routing;
            }
            if (hasCompareContext && LooksLikeAlternativeRecommendationRequest(text))
            {
                PrepareAlternativeRecommendationIntent(effectiveIntent, conversationProfile);

                routing.FlowType = ChatFlowType.Refinement;
                routing.ShouldUseDeterministicFlow = true;
                routing.ShouldUseAiFallback = false;
                routing.ShouldUseRag = false;
                routing.Reason = "Alternative cheaper option from compare context";
                return routing;
            }
            if (ShouldUseCompareFollowUp(hasCompareContext, text, effectiveIntent, conversationProfile))
            {
                routing.FlowType = ChatFlowType.Compare;
                routing.ShouldUseDeterministicFlow = true;
                routing.ShouldUseAiFallback = false;
                routing.ShouldUseRag = false;
                routing.Reason = "Forced by compare follow-up";
                return routing;
            }
            if (ShouldUseLookupFollowUp(hasLookupContext, hasRecommendationContext, text, effectiveIntent))
            {
                routing.FlowType = ChatFlowType.ProductLookup;
                routing.ShouldUseDeterministicFlow = true;
                routing.ShouldUseAiFallback = false;
                routing.ShouldUseRag = false;
                routing.Reason = "Forced by lookup follow-up";
                return routing;
            }

            if (FlowIntentHeuristics.IsStaticKnowledgeQuestion(text))
            {
                routing.FlowType = ChatFlowType.Unknown;
                routing.ShouldUseDeterministicFlow = false;
                routing.ShouldUseAiFallback = true;
                routing.ShouldUseRag = true;
                routing.Reason = "Static knowledge question overrides conversation context";
                return routing;
            }

            // 1) Trust explicit intent first.

            if (ShouldForceOrderLookup(effectiveIntent))
            {
                routing.FlowType = ChatFlowType.OrderLookup;
                routing.ShouldUseDeterministicFlow = true;
                routing.ShouldUseAiFallback = false;
                routing.ShouldUseRag = false;
                routing.Reason = "Forced by explicit order lookup intent";
                return routing;
            }
            if (ShouldRouteToRagPolicy(effectiveIntent, text))
            {
                routing.FlowType = ChatFlowType.RagPolicy;
                routing.ShouldUseDeterministicFlow = true;
                routing.ShouldUseAiFallback = false;
                routing.ShouldUseRag = true;
                routing.Reason = "Forced by policy/FAQ question";
                return routing;
            }
            if (LooksLikeAlternativeRecommendationRequest(text) && hasRecommendationContext)
            {
                routing.FlowType = ChatFlowType.Refinement;
                routing.ShouldUseDeterministicFlow = true;
                routing.ShouldUseAiFallback = false;
                routing.ShouldUseRag = false;
                routing.Reason = "Forced alternative recommendation before compare";
                return routing;
            }
            if (hasCompareContext &&
      string.Equals(effectiveIntent.FollowUpType, "compare_feature", StringComparison.OrdinalIgnoreCase) &&
      !LooksLikeAlternativeRecommendationRequest(text))
            {
                routing.FlowType = ChatFlowType.Compare;
                routing.ShouldUseDeterministicFlow = true;
                routing.ShouldUseAiFallback = false;
                routing.ShouldUseRag = false;
                routing.Reason = "Forced compare feature follow-up";
                return routing;
            }
            if (LooksLikeAlternativeRecommendationRequest(text) && hasCompareContext)
            {
                PrepareAlternativeRecommendationIntent(effectiveIntent, conversationProfile);


                routing.FlowType = ChatFlowType.Recommendation;
                routing.ShouldUseDeterministicFlow = true;
                routing.ShouldUseAiFallback = false;
                routing.ShouldUseRag = true;
                routing.Reason = "Forced alternative recommendation from compare context";
                return routing;
            }
            if (IsProductCategoryQuestion(text, effectiveIntent))
            {
                effectiveIntent.IntentType = "product_lookup";
                effectiveIntent.IsDirectProductLookup = true;
                effectiveIntent.IsDirectCompare = false;
                effectiveIntent.LookupField = "category";

                return RouteTo(
                    ChatFlowType.ProductLookup,
                    "Forced by product category question");
            }
            if (hasCompareContext &&
      HasExclusionConstraint(effectiveIntent) &&
      string.Equals(effectiveIntent.FollowUpType, "exclude", StringComparison.OrdinalIgnoreCase))
            {
                return new FlowRoutingResult
                {
                    FlowType = ChatFlowType.Unknown,
                    ShouldUseDeterministicFlow = false,
                    ShouldUseAiFallback = false,
                    ShouldUseRag = false,
                    Reason = "Ambiguous exclusion while compare context is active"
                };
            }
            if (string.Equals(effectiveIntent.FollowUpType, "compare_missing_product", StringComparison.OrdinalIgnoreCase))
            {
                // Case 1: user vừa trả lời sản phẩm thứ 2
                if (hasCompareContext &&
                    effectiveIntent.MentionedProducts.Count == 1)
                {
                    var existingProducts = conversationProfile?.LastComparedProducts ?? new List<string>();

                    var combinedProducts = existingProducts
                        .Concat(effectiveIntent.MentionedProducts)
                        .Where(x => !string.IsNullOrWhiteSpace(x))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();

                    if (combinedProducts.Count >= 2)
                    {
                        effectiveIntent.MentionedProducts = combinedProducts;

                        return new FlowRoutingResult
                        {
                            FlowType = ChatFlowType.Compare,
                            ShouldUseDeterministicFlow = true,
                            ShouldUseAiFallback = false,
                            ShouldUseRag = false,
                            Reason = "Recovered compare from missing product follow-up"
                        };
                    }
                }

                // Case 2: thiếu sản phẩm → hỏi lại
                return new FlowRoutingResult
                {
                    FlowType = ChatFlowType.Unknown,
                    ShouldUseDeterministicFlow = false,
                    ShouldUseAiFallback = false,
                    ShouldUseRag = false,
                    Reason = "Compare missing second product"
                };
            }
            if (LooksLikePickOneRequest(text) &&
     hasCompareContext &&
     conversationProfile?.LastComparedProducts != null &&
     conversationProfile.LastComparedProducts.Count >= 2)
            {
                effectiveIntent.MentionedProducts = conversationProfile.LastComparedProducts
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Take(2)
                    .ToList();

                effectiveIntent.IntentType = "compare";
                effectiveIntent.RouteFlow = ChatFlowType.Compare;
                effectiveIntent.IsDirectCompare = true;
                effectiveIntent.IsFollowUp = true;
                effectiveIntent.FollowUpType = "compare_feature";
                effectiveIntent.ComparisonFeature ??= "decision";
                effectiveIntent.IsOpenRecommendation = false;
                effectiveIntent.IsDirectProductLookup = false;
                effectiveIntent.LookupField = null;

                routing.FlowType = ChatFlowType.Compare;
                routing.ShouldUseDeterministicFlow = true;
                routing.ShouldUseAiFallback = false;
                routing.ShouldUseRag = false;
                routing.Reason = "Pick one from active compare context";
                return routing;
            }
            effectiveIntent.IsOpenRecommendation = false;

            if (ShouldForceDirectCompare(effectiveIntent))
            {
                routing.FlowType = ChatFlowType.Compare;
                routing.ShouldUseDeterministicFlow = true;
                routing.ShouldUseAiFallback = false;
                routing.ShouldUseRag = false;
                routing.Reason = "Forced by explicit compare intent";
                return routing;
            }
            if (IsExplicitCompareRequest(text, effectiveIntent) &&
    effectiveIntent.MentionedProducts.Count == 1)
            {
                return new FlowRoutingResult
                {
                    FlowType = ChatFlowType.Unknown,
                    ShouldUseDeterministicFlow = false,
                    ShouldUseAiFallback = false,
                    ShouldUseRag = false,
                    Reason = "Explicit compare but only one product resolved"
                };
            }
            if (hasCompareContext &&
     effectiveIntent.MentionedProducts.Count == 1 &&
     string.IsNullOrWhiteSpace(effectiveIntent.FollowUpType) &&
     !effectiveIntent.IsDirectProductLookup &&
     string.IsNullOrWhiteSpace(effectiveIntent.LookupField))
            {
                var existingProducts = conversationProfile?.LastComparedProducts ?? new List<string>();

                var combinedProducts = existingProducts
                    .Concat(effectiveIntent.MentionedProducts)
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                if (combinedProducts.Count >= 2)
                {
                    effectiveIntent.MentionedProducts = combinedProducts;
                    effectiveIntent.IntentType = "compare";
                    effectiveIntent.IsDirectCompare = true;
                    effectiveIntent.IsDirectProductLookup = false;
                    effectiveIntent.LookupField = null;
                    effectiveIntent.RouteFlow = ChatFlowType.Compare;

                    return new FlowRoutingResult
                    {
                        FlowType = ChatFlowType.Compare,
                        ShouldUseDeterministicFlow = true,
                        ShouldUseAiFallback = false,
                        ShouldUseRag = false,
                        Reason = "Recovered compare from single product answer"
                    };
                }
            }
            if (LooksLikeBudgetExpansion(text) &&
    hasRecommendationContext &&
    !hasCompareContext &&
    !hasLookupContext)
            {
                effectiveIntent.IntentType = "refine";
                effectiveIntent.RouteFlow = ChatFlowType.Refinement;
                effectiveIntent.IsFollowUp = true;
                effectiveIntent.FollowUpType = "expand_recommendation";
                effectiveIntent.IsDirectProductLookup = false;
                effectiveIntent.LookupField = null;

                routing.FlowType = ChatFlowType.Refinement;
                routing.ShouldUseDeterministicFlow = true;
                routing.ShouldUseAiFallback = false;
                routing.ShouldUseRag = false;
                routing.Reason = "Budget expansion refinement";
                return routing;
            }
            if (ShouldForceDirectProductLookup(effectiveIntent))
            {
                routing.FlowType = ChatFlowType.ProductLookup;
                routing.ShouldUseDeterministicFlow = true;
                routing.ShouldUseAiFallback = false;
                routing.ShouldUseRag = false;
                routing.Reason = "Forced by explicit product lookup intent";
                return routing;
            }
            if (string.Equals(conversationProfile?.ActiveFlow, ChatFlowType.ProductLookup, StringComparison.OrdinalIgnoreCase) &&
    IsLookupReferenceFollowUp(text))
            {
                routing.FlowType = ChatFlowType.ProductLookup;
                routing.ShouldUseDeterministicFlow = true;
                routing.ShouldUseAiFallback = false;
                routing.ShouldUseRag = false;
                routing.Reason = "Forced by product lookup reference follow-up";
                return routing;
            }

            if (string.Equals(conversationProfile?.ActiveFlow, ChatFlowType.OrderLookup, StringComparison.OrdinalIgnoreCase) &&
                IsOrderReferenceFollowUp(text))
            {
                routing.FlowType = ChatFlowType.OrderLookup;
                routing.ShouldUseDeterministicFlow = true;
                routing.ShouldUseAiFallback = false;
                routing.ShouldUseRag = false;
                routing.Reason = "Forced by order lookup reference follow-up";
                return routing;
            }
            if (LooksLikeBareCompareCurrentListRequest(text) &&
    hasRecommendationContext)
            {
                var currentCount = conversationProfile?.CurrentRecommendedProducts?.Count
                    ?? conversationProfile?.LastRecommendedProducts?.Count
                    ?? 0;

                if (currentCount > 2)
                {
                    routing.FlowType = ChatFlowType.Unknown;
                    routing.ShouldUseDeterministicFlow = false;
                    routing.ShouldUseAiFallback = false;
                    routing.ShouldUseRag = false;
                    routing.Reason = "Bare compare request with multiple recommendation candidates";
                    return routing;
                }

                effectiveIntent.IntentType = "compare";
                effectiveIntent.RouteFlow = ChatFlowType.Compare;
                effectiveIntent.IsDirectCompare = true;
                effectiveIntent.IsFollowUp = true;
                effectiveIntent.FollowUpType = "compare";
                effectiveIntent.IsOpenRecommendation = false;

                effectiveIntent.ExcludedBrands.Clear();
                effectiveIntent.ExcludedProducts.Clear();
                effectiveIntent.ExcludedCategories.Clear();

                routing.FlowType = ChatFlowType.Compare;
                routing.ShouldUseDeterministicFlow = true;
                routing.ShouldUseAiFallback = false;
                routing.ShouldUseRag = false;
                routing.Reason = "Bare compare current recommendation list";
                return routing;
            }
            if (hasRecommendationContext &&
    HasExclusionConstraint(effectiveIntent) &&
    ExcludedBrandNotInCurrentRecommendation(effectiveIntent, conversationProfile))
            {
                routing.FlowType = ChatFlowType.Unknown;
                routing.ShouldUseDeterministicFlow = false;
                routing.ShouldUseAiFallback = false;
                routing.ShouldUseRag = false;
                routing.Reason = "Excluded brand not present in current recommendation list";
                return routing;
            }
            if (!IsExplicitCompareRequest(text, effectiveIntent) &&
    HasExclusionConstraint(effectiveIntent))
            {
                if (hasRecommendationContext || effectiveIntent.IsFollowUp)
                {
                    MarkAsRefinementExclude(effectiveIntent);
                    ClearCompareContext(conversationProfile);

                    return RouteTo(
                        ChatFlowType.Refinement,
                        "Recommendation refinement with exclusion");
                }

                if (IsFreshRecommendationWithExclusion(effectiveIntent))
                {
                    MarkAsFreshRecommendation(effectiveIntent);
                    ClearCompareContext(conversationProfile);

                    return RouteTo(
                        ChatFlowType.Recommendation,
                        "Fresh recommendation with exclusion",
                        useRag: true);
                }
            }

            if (ShouldForceSearchFromIntent(effectiveIntent))
            {
                if (hasRecommendationContext && LooksLikeCategoryRefinement(text, effectiveIntent))
                {
                    effectiveIntent.IntentType = "refine";
                    effectiveIntent.RouteFlow = ChatFlowType.Refinement;
                    effectiveIntent.IsFollowUp = true;
                    effectiveIntent.FollowUpType = "narrow_refinement";

                    routing.FlowType = ChatFlowType.Refinement;
                    routing.ShouldUseDeterministicFlow = true;
                    routing.ShouldUseAiFallback = false;
                    routing.ShouldUseRag = false;
                    routing.Reason = "Category search converted to recommendation refinement";
                    return routing;
                }

                routing.FlowType = ChatFlowType.ProductSearch;
                routing.ShouldUseDeterministicFlow = true;
                routing.ShouldUseAiFallback = false;
                routing.ShouldUseRag = false;
                routing.Reason = "Forced by explicit product search intent";
                return routing;
            }
            if (effectiveIntent.Action == ConversationAction.ChangeProduct ||
    string.Equals(effectiveIntent.FollowUpType, "change_product", StringComparison.OrdinalIgnoreCase))
            {
                routing.FlowType = ChatFlowType.Refinement;
                routing.ShouldUseDeterministicFlow = true;
                routing.ShouldUseAiFallback = false;
                routing.ShouldUseRag = false;
                routing.Reason = "Forced by ChangeProduct action";
                return routing;
            }
            switch (contextDecision)
            {
                case RecommendationContextDecision.New:
                    ClearCompareContext(conversationProfile);

                    return RouteTo(
                        ChatFlowType.Recommendation,
                        "ContextDecision:New",
                        useRag: true);

                case RecommendationContextDecision.Continue:
                    if (ShouldTreatExpandAsRefinement(effectiveIntent, text))
                    {
                        return RouteTo(
                            ChatFlowType.Refinement,
                            "ContextDecision:Continue converted to Refinement");
                    }

                    return RouteTo(
                        ChatFlowType.Recommendation,
                        "ContextDecision:Continue",
                        useRag: true);

                case RecommendationContextDecision.Refine:
                    ClearCompareContext(conversationProfile);

                    return RouteTo(
                        ChatFlowType.Refinement,
                        "ContextDecision:Refine");

                case RecommendationContextDecision.Pivot:
                    if (IsClearBaseRouting(baseRouting))
                    {
                        baseRouting.ShouldUseDeterministicFlow = true;
                        baseRouting.ShouldUseAiFallback = false;
                        baseRouting.Reason = $"ContextDecision:Pivot -> {baseRouting.Reason}";
                        return baseRouting;
                    }

                    return RouteTo(
                        ChatFlowType.Unknown,
                        "ContextDecision:Pivot but base routing is unknown",
                        useAiFallback: true);

                case RecommendationContextDecision.Ambiguous:
                    return new FlowRoutingResult
                    {
                        FlowType = ChatFlowType.Unknown,
                        ShouldUseDeterministicFlow = false,
                        ShouldUseAiFallback = false,
                        ShouldUseRag = false,
                        Reason = "ContextDecision:Ambiguous - ask clarification"
                    };
            }

            if (ShouldForceRecommendationFromIntent(effectiveIntent))
            {
                routing.FlowType = ChatFlowType.Recommendation;
                routing.ShouldUseDeterministicFlow = true;
                routing.ShouldUseAiFallback = false;
                routing.ShouldUseRag = true;
                routing.Reason = "Forced by explicit recommendation intent";
                return routing;
            }

            bool hasStrongPolicyDecision =
     contextDecision == RecommendationContextDecision.New ||
     contextDecision == RecommendationContextDecision.Continue ||
     contextDecision == RecommendationContextDecision.Refine ||
     contextDecision == RecommendationContextDecision.Pivot ||
     contextDecision == RecommendationContextDecision.Ambiguous;

            if (!hasStrongPolicyDecision && !LooksLikeNewStandaloneRequest(text, effectiveIntent))
            {
                if (ShouldUseLookupFollowUp(hasLookupContext, hasRecommendationContext, text, effectiveIntent))
                {
                    routing.FlowType = ChatFlowType.ProductLookup;
                    routing.ShouldUseDeterministicFlow = true;
                    routing.ShouldUseAiFallback = false;
                    routing.ShouldUseRag = false;
                    routing.Reason = "Forced by lookup follow-up context fallback";
                    return routing;
                }

                if (ShouldUseCompareFollowUp(hasCompareContext, text, effectiveIntent, conversationProfile))
                {
                    routing.FlowType = ChatFlowType.Compare;
                    routing.ShouldUseDeterministicFlow = true;
                    routing.ShouldUseAiFallback = false;
                    routing.ShouldUseRag = false;
                    routing.Reason = "Forced by compare follow-up context fallback";
                    return routing;
                }

                if (ShouldUseRecommendationRefinement(hasRecommendationContext, effectiveIntent, text))
                {
                    routing.FlowType = ChatFlowType.Refinement;
                    routing.ShouldUseDeterministicFlow = true;
                    routing.ShouldUseAiFallback = false;
                    routing.ShouldUseRag = false;
                    routing.Reason = "Forced by recommendation follow-up refinement fallback";
                    return routing;
                }

                if (hasRecommendationContext &&
                    (string.Equals(effectiveIntent.IntentType, "refine", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(effectiveIntent.IntentType, "followup", StringComparison.OrdinalIgnoreCase) ||
                     effectiveIntent.IsFollowUp))
                {
                    routing.FlowType = ChatFlowType.RecommendationFollowUp;
                    routing.ShouldUseDeterministicFlow = true;
                    routing.ShouldUseAiFallback = false;
                    routing.ShouldUseRag = false;
                    routing.Reason = "Forced by recommendation follow-up context fallback";
                    return routing;
                }
            }

            if (FlowIntentHeuristics.IsHardFilterOnlySearch(effectiveIntent, text) &&
    !hasRecommendationContext &&
    !HasExclusionConstraint(effectiveIntent))
            {
                routing.FlowType = ChatFlowType.ProductSearch;
                routing.ShouldUseDeterministicFlow = true;
                routing.ShouldUseAiFallback = false;
                routing.ShouldUseRag = false;
                routing.Reason = "Forced by hard-filter-only search rule";
                return routing;
            }

            return routing;
        }


        private static bool ContainsAny(string text, params string[] candidates)
        {
            if (string.IsNullOrWhiteSpace(text))
                return false;

            foreach (var candidate in candidates)
            {
                if (!string.IsNullOrWhiteSpace(candidate) &&
                    text.Contains(candidate, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        private static bool HasRecommendationContext(CustomerPreferenceProfile? profile)
        {
            return profile != null &&
                   profile.HasActiveRecommendationContext &&
                   (
                       profile.CurrentRecommendedProducts?.Count > 0 ||
                       profile.LastRecommendedProducts?.Count > 0 ||
                       profile.BaseRecommendedProducts?.Count > 0
                   );
        }
        private static bool HasStrongLookupContext(CustomerPreferenceProfile? profile)
        {
            if (profile == null)
                return false;

            return
                string.Equals(profile.ActiveFlow, ChatFlowType.ProductLookup, StringComparison.OrdinalIgnoreCase) ||
                profile.LastLookupProductId.HasValue ||
                !string.IsNullOrWhiteSpace(profile.LastLookupProductName) ||
                !string.IsNullOrWhiteSpace(profile.LastResolvedProductName);
        }
        private static bool ShouldForceSoftRecommendationRefinement(
    string message,
    ParsedIntent intent,
    CustomerPreferenceProfile? profile,
    bool hasRecommendationContext,
    bool hasCompareContext)
        {
            if (!hasRecommendationContext)
                return false;

            if (hasCompareContext)
                return false;
            if (LooksLikeRankingFromCurrentRecommendationList(message) ||
     string.Equals(intent.FollowUpType, "rank_current_list", StringComparison.OrdinalIgnoreCase) ||
     intent.IsProductRankingQuery)
            {
                return false;
            }
            if (HasStrongLookupContext(profile) &&
     string.Equals(profile?.ActiveFlow, ChatFlowType.ProductLookup, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (ShouldForceOrderLookup(intent))
                return false;

            if (ShouldRouteToRagPolicy(intent, message))
                return false;

            if (ShouldForceDirectCompare(intent))
                return false;

            if (HasAnyNamedProducts(intent, minimumCount: 2))
                return false;
            if (LooksLikeRankingFromCurrentRecommendationList(message))
                return false;
            return LooksLikeSoftPreferenceRefinement(message);
        }
        private static bool HasCompareContext(CustomerPreferenceProfile? profile)
        {
            if (profile == null)
                return false;

            bool activeCompare =
                string.Equals(profile.ActiveFlow, ChatFlowType.Compare, StringComparison.OrdinalIgnoreCase);

            bool hasComparedProducts =
                profile.LastComparedProducts != null &&
                profile.LastComparedProducts.Count >= 1;

            bool hasMentionedCompareProducts =
                profile.LastMentionedProducts != null &&
                profile.LastMentionedProducts.Count >= 2;

            return activeCompare ||
                   (profile.HasActiveCompareContext && (hasComparedProducts || hasMentionedCompareProducts));
        }

        private static bool HasLookupContext(CustomerPreferenceProfile? profile)
        {
            return profile != null &&
                   (
                       profile.LastLookupProductId.HasValue ||
                       !string.IsNullOrWhiteSpace(profile.LastLookupProductName) ||
                       profile.LastRecommendedProducts?.Count > 0 ||
                       profile.LastMentionedProducts?.Count > 0 ||
                       profile.CurrentRecommendedProducts?.Count > 0
                   );
        }

        private static bool ShouldForceOrderLookup(ParsedIntent? intent)
        {
            if (intent == null) return false;

            return string.Equals(intent.IntentType, "order_lookup", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(intent.RouteFlow, ChatFlowType.OrderLookup, StringComparison.OrdinalIgnoreCase);
        }

        private static bool ShouldForceDirectCompare(ParsedIntent? intent)
        {
            if (intent == null) return false;

            bool namesTwoProducts = intent.MentionedProducts != null &&
                                    intent.MentionedProducts
                                        .Where(x => !string.IsNullOrWhiteSpace(x))
                                        .Distinct(StringComparer.OrdinalIgnoreCase)
                                        .Count() >= 2;


            if (!namesTwoProducts)
                return false;

            return namesTwoProducts &&
                   (intent.IsDirectCompare ||
                    string.Equals(intent.IntentType, "compare", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(intent.RouteFlow, ChatFlowType.Compare, StringComparison.OrdinalIgnoreCase));
        }

        private static bool ShouldForceServiceOrPolicy(ParsedIntent? intent, string message)
        {
            if (intent == null)
                return FlowIntentHeuristics.IsStaticKnowledgeQuestion(message);

            return string.Equals(intent.IntentType, ChatFlowType.ServiceInfo, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(intent.IntentType, ChatFlowType.PolicyInfo, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(intent.RouteFlow, ChatFlowType.ServiceInfo, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(intent.RouteFlow, ChatFlowType.PolicyInfo, StringComparison.OrdinalIgnoreCase);

        }
        private static bool ShouldForceDirectProductLookup(ParsedIntent? intent)
        {
            if (intent == null) return false;

            bool hasProduct =
                intent.MentionedProducts != null &&
                intent.MentionedProducts
                    .Any(x => !string.IsNullOrWhiteSpace(x));

            bool hasLookupField =
                !string.IsNullOrWhiteSpace(intent.LookupField);

            return hasProduct &&
                   (
                       intent.IsDirectProductLookup ||
                       string.Equals(intent.IntentType, "product_lookup", StringComparison.OrdinalIgnoreCase) ||
                       string.Equals(intent.RouteFlow, ChatFlowType.ProductLookup, StringComparison.OrdinalIgnoreCase) ||
                       hasLookupField
                   );
        }

        private static bool ShouldForceRecommendationFromIntent(ParsedIntent? intent)
        {
            if (intent == null) return false;

            if (ShouldForceOrderLookup(intent) ||
                ShouldForceDirectCompare(intent) ||
                ShouldForceDirectProductLookup(intent) ||
                ShouldForceSearchFromIntent(intent))
            {
                return false;
            }

            return string.Equals(intent.IntentType, "recommend", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(intent.RouteFlow, ChatFlowType.Recommendation, StringComparison.OrdinalIgnoreCase) ||
                   intent.IsBrandSwitch;
        }

        private static bool ShouldForceSearchFromIntent(ParsedIntent? intent)
        {
            if (intent == null) return false;

            return string.Equals(intent.IntentType, "product_search", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(intent.RouteFlow, ChatFlowType.ProductSearch, StringComparison.OrdinalIgnoreCase);
        }

        private static bool ShouldUseLookupFollowUp(
            bool hasLookupContext,
            bool hasRecommendationContext,
            string message,
            ParsedIntent effectiveIntent)
        {
            // Cho phép lookup follow-up nếu có lookup context HOẶC recommendation context
            if (!hasLookupContext && !hasRecommendationContext)
                return false;
            if (hasRecommendationContext &&
    LooksLikeRecommendationRefinementText(message) &&
    !IsLookupReferenceFollowUp(message))
            {
                return false;
            }
            if (hasRecommendationContext &&
    string.Equals(effectiveIntent.FollowUpType, "soft_preference", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (hasRecommendationContext &&
                LooksLikeSoftPreferenceRefinement(message))
            {
                return false;
            }
            if (LooksLikeExplicitCompareQuestion(message, effectiveIntent))
                return false;

            if (ShouldForceDirectCompare(effectiveIntent) ||
                ShouldForceRecommendationFromIntent(effectiveIntent) ||
                ShouldForceSearchFromIntent(effectiveIntent) ||
                HasAnyNamedProducts(effectiveIntent, minimumCount: 2))
            {
                return false;
            }

            if (effectiveIntent.IsDirectProductLookup)
                return true;

            if (!string.IsNullOrWhiteSpace(effectiveIntent.LookupField) &&
                IsLookupReferenceFollowUp(message))
            {
                return true;
            }

            return LookupConversationRules.LooksLikeLookupFollowUp(message);
        }

        private static bool ShouldUseCompareFollowUp(
            bool hasCompareContext,
            string message,
            ParsedIntent effectiveIntent,
            CustomerPreferenceProfile profile)
        {
            if (!hasCompareContext)
                return false;
            if (string.Equals(effectiveIntent.FollowUpType, "rerank_previous_list", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (string.Equals(effectiveIntent.FollowUpType, "pick_best", StringComparison.OrdinalIgnoreCase))
            {
                return profile?.LastComparedProducts != null &&
                       profile.LastComparedProducts.Count >= 2;
            }
            if (HasExclusionConstraint(effectiveIntent) ||
    string.Equals(effectiveIntent.FollowUpType, "exclude", StringComparison.OrdinalIgnoreCase) ||
    string.Equals(effectiveIntent.FollowUpType, "exclude_product", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            bool looksCompareFeature =
                CompareConversationRules.IsCompareFeatureFollowUpQuestion(effectiveIntent, profile, message) ||
                IsShortComparePriceFollowUp(message, effectiveIntent) ||
                LooksLikeExplicitCompareQuestion(message, effectiveIntent);

            if (string.Equals(effectiveIntent.IntentType, "refine", StringComparison.OrdinalIgnoreCase) &&
                !looksCompareFeature)
            {
                return false;
            }

            if (string.Equals(effectiveIntent.IntentType, "refine", StringComparison.OrdinalIgnoreCase) &&
                !CompareConversationRules.IsCompareFeatureFollowUpQuestion(effectiveIntent, profile, message) &&
                !LooksLikeExplicitCompareQuestion(message, effectiveIntent))
            {
                return false;
            }
            if (LooksLikeAlternativeRecommendationRequest(message))
                return false;
            if (ShouldForceRecommendationFromIntent(effectiveIntent) ||
     ShouldForceSearchFromIntent(effectiveIntent))
            {
                return false;
            }
            if (ShouldForceDirectProductLookup(effectiveIntent) && !looksCompareFeature)
            {
                return false;
            }
            if (ShouldForceDirectProductLookup(effectiveIntent) &&
                !LooksLikeExplicitCompareQuestion(message, effectiveIntent) &&
                !CompareConversationRules.IsCompareFeatureFollowUpQuestion(effectiveIntent, profile, message))
            {
                return false;
            }
            if (string.Equals(effectiveIntent.IntentType, "compare", StringComparison.OrdinalIgnoreCase))
                return true;

            if (!effectiveIntent.IsFollowUp && HasAnyNamedProducts(effectiveIntent, minimumCount: 2))
                return true;

            return looksCompareFeature;
        }

        private static bool ShouldUseRecommendationListCompare(
            bool hasRecommendationContext,
            string message,
            ParsedIntent effectiveIntent)
        {
            if (!hasRecommendationContext || effectiveIntent == null)
                return false;

            // Nếu message chứa "so sánh" và có reference đến danh sách, ưu tiên compare flow
            // KHÔNG bị block bởi product_search intent
            bool hasCompareWord = NormalizeText(message).Contains("so sanh") ||
                                 NormalizeText(message).Contains("so voi") ||
                                 NormalizeText(message).Contains("uu nhuoc") ||
                                 NormalizeText(message).Contains("nhuoc diem");
            
            bool looksLikeCompare = LooksLikeExplicitCompareQuestion(message, effectiveIntent);
            bool hasListRef = HasRecommendationListReference(message);

            // Nếu có cờ compare rõ ràng, cho phép compare flow bất kể intent type
            if (hasCompareWord && hasListRef)
            {
                return true;
            }

            if (ShouldForceRecommendationFromIntent(effectiveIntent) ||
                ShouldForceDirectProductLookup(effectiveIntent))
            {
                return false;
            }
            if (ShouldForceSearchFromIntent(effectiveIntent) && !(looksLikeCompare && hasListRef))
            {
                return false;
            }

            return looksLikeCompare && hasListRef;
        }

        private static bool HasRecommendationListReference(string message)
        {
            var text = (message ?? string.Empty).Trim().ToLowerInvariant();

            return text.Contains("đầu tiên") ||
                   text.Contains("dau tien") ||
                   text.Contains("thứ ") ||
                   text.Contains("thu ") ||
                   text.Contains("thứ hai") ||
                   text.Contains("thu hai") ||
                   text.Contains("thứ ba") ||
                   text.Contains("thu ba") ||
                   text.Contains("thứ tư") ||
                   text.Contains("thu tu") ||
                   text.Contains("cuối") ||
                   text.Contains("cuoi") ||
                   text.Contains("xe trên") ||
                   text.Contains("xe tren") ||
                   text.Contains("xe đó") ||
                   text.Contains("xe do") ||
                   text.Contains("mau trên") ||
                   text.Contains("mau tren") ||
                   text.Contains("mau đó") ||
                   text.Contains("mau do") ||
                   text.Contains("con trên") ||
                   text.Contains("con tren") ||
                   text.Contains("con đó") ||
                   text.Contains("con do") ||
                   text.Contains("tất cả") ||
                   text.Contains("tat ca") ||
                   text.Contains("tất cả xe") ||
                   text.Contains("tat ca xe") ||
                   text.Contains("các xe trên") ||
                   text.Contains("cac xe tren") ||
                   text.Contains("các mẫu trên") ||
                   text.Contains("cac mau tren") ||
                   text.Contains("những xe trên") ||
                   text.Contains("nhung xe tren") ||
                   text.Contains("những mẫu trên") ||
                   text.Contains("nhung mau tren") ||
                   text.Contains("cả xe trên") ||
                   text.Contains("ca xe tren") ||
                   text.Contains("hết xe") ||
                   text.Contains("het xe") ||
                   text.Contains("hết mẫu") ||
                   text.Contains("het mau");
        }
        private static bool IsLookupReferenceFollowUp(string text)
        {
            text = NormalizeText(text);

            return text.Contains("con đầu tiên") ||
                   text.Contains("mẫu đầu tiên") ||
                   text.Contains("xe đầu tiên") ||
                   text.Contains("xe này") ||
                   text.Contains("xe nay") ||
                   text.Contains("mẫu này") ||
                   text.Contains("mau nay") ||
                   text.Contains("con này") ||
                   text.Contains("con nay") ||
                   text.Contains("xe trên") ||
                   text.Contains("xe tren") ||
                   text.Contains("mẫu trên") ||
                   text.Contains("mau tren") ||
                   text.Contains("mẫu đó") ||
                   text.Contains("mau do") ||
                   text.Contains("con đó") ||
                   text.Contains("con do") ||
                   text.Contains("xe đó") ||
                   text.Contains("xe do") ||
                   text.Contains("xe thu 2") ||
                   text.Contains("xe cuoi") ||
                   text.Contains("xe cuoi cung") ||
                    text.Contains("xe cuối") ||
                   text.Contains("xe cuối cùng") ||
text.Contains("mau thu 2") ||
text.Contains("con thu 2") ||
text.Contains("xe thu hai") ||
text.Contains("mau thu hai") ||
text.Contains("con thu hai") ||
text.Contains("xe so 2") ||
text.Contains("mau so 2") ||
text.Contains("con so 2") ||
text.Contains("thu 2") ||
text.Contains("thu hai") ||
                   text.Contains("mẫu kia") ||
                   text.Contains("con kia") ||
                   text.Contains("mau kia") ||
                   text.Contains("xe kia") ||
                   text.Contains("con dau tien") ||
                   text.Contains("mau dau tien") ||
                   text.Contains("xe dau tien");
        }

        private static bool LooksLikeVagueRecommendationProductReference(string text)
        {
            text = NormalizeText(text);

            bool hasVagueReference =
                text.Contains("xe nay") ||
                text.Contains("mau nay") ||
                text.Contains("con nay") ||
                text.Contains("chiec nay") ||
                text.Contains("cai nay");

            bool hasOrdinalReference =
                text.Contains("dau tien") ||
                text.Contains("thu nhat") ||
                text.Contains("thu 1") ||
                text.Contains("cuoi") ||
                text.Contains("thu 2") ||
                text.Contains("thu hai") ||
                text.Contains("thu 3") ||
                text.Contains("thu ba");

            return hasVagueReference && !hasOrdinalReference;
        }

        private static bool LooksLikeSemanticRecommendationRequest(string text, ParsedIntent intent)
        {
            text = NormalizeText(text);
            if (string.IsNullOrWhiteSpace(text))
                return false;

            bool hasOneMentionedProduct =
    intent?.MentionedProducts?.Count(x => !string.IsNullOrWhiteSpace(x)) == 1;

            bool hasProductConsultCue =
                ContainsAny(text,
                    "tu van",
                    "goi y",
                    "nen mua",
                    "co nen mua",
                    "phu hop",
                    "danh gia",
                    "review");

            if (hasOneMentionedProduct && hasProductConsultCue)
                return true;

            if (intent?.MentionedProducts?.Any(x => !string.IsNullOrWhiteSpace(x)) == true)
                return false;

            var hasConnector =
                text.Contains(" nhung ") ||
                text.Contains(" ma ") ||
                text.Contains(" uu tien ") ||
                text.Contains(" muon ");

            var hasNeed =
                !string.IsNullOrWhiteSpace(intent?.Category) ||
                !string.IsNullOrWhiteSpace(intent?.Target) ||
                intent?.ForSchool == true ||
                intent?.ForWork == true ||
                intent?.WantsFuelSaving == true ||
                intent?.WantsLargeStorage == true ||
                intent?.WantsEasyControl == true ||
                intent?.NeedsLowSeat == true ||
                intent?.RequestedStyles?.Any() == true ||
                text.Contains("xe ga") ||
                text.Contains("xe so") ||
                text.Contains("may khoe") ||
                text.Contains("may manh") ||
                text.Contains("tiet kiem xang") ||
                text.Contains("di hoc") ||
                text.Contains("di lam") ||
                text.Contains("xe nu") ||
                text.Contains("cho nu") ||
                text.Contains("hop nu") ||
                text.Contains("gia re");

            return hasNeed && (hasConnector || text.StartsWith("xe "));
        }

        private static bool LooksLikeExplicitProductLookupOverride(string text, ParsedIntent intent)
        {
            text = NormalizeText(text);
            if (string.IsNullOrWhiteSpace(text))
                return false;

            bool hasLookupCue =
                Regex.IsMatch(text, @"\b(cho\s+xem|xem|gia\s+xe|gia|con\s+hang|ton\s+kho)\b", RegexOptions.IgnoreCase) ||
                Regex.IsMatch(text, @"\b.+\s+(?:con\s+hang|con|co)\s+(?:khong|ko|k)\b", RegexOptions.IgnoreCase);

            if (!hasLookupCue)
                return false;

            if (intent.MentionedProducts?.Any(x => !string.IsNullOrWhiteSpace(x)) == true)
                return true;

            var candidate = Regex.Replace(
                text,
                @"\b(cho\s+xem|xem\s+thu|xem|gia\s+xe|gia|bao\s+nhieu|con\s+hang|ton\s+kho|co\s+khong|con\s+khong|xe|mau|con)\b",
                " ",
                RegexOptions.IgnoreCase);

            candidate = Regex.Replace(candidate, @"\b(khong|ko|k)\b\s*$", " ", RegexOptions.IgnoreCase);
            candidate = Regex.Replace(candidate, @"\s+", " ").Trim();

            if (string.IsNullOrWhiteSpace(candidate))
                return false;

            var tokens = candidate.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 2)
                return false;

            bool containsKnownBrand =
                ContainsAny(candidate, "honda", "yamaha", "suzuki", "sym", "piaggio");

            bool isOnlyBrand =
                containsKnownBrand &&
                tokens.Length == 1;

            return !isOnlyBrand && (containsKnownBrand || tokens.Any(t => t.Any(char.IsDigit)));
        }

        private static bool IsOrderReferenceFollowUp(string text)
        {
            text = NormalizeText(text);

            return text.Contains("don kia") ||
                   text.Contains("don do") ||
                   text.Contains("don nay") ||
                   text.Contains("ma kia") ||
                   text.Contains("ma do") ||
                   text.Contains("ma nay") ||
                   text.Contains("co giao chua") ||
                   text.Contains("giao chua") ||
                   text.Contains("dang giao chua") ||
                   text.Contains("thanh toan chua") ||
                   text.Contains("da thanh toan") ||
                   text.Contains("tra tien chua") ||
                   text.Contains("da tra tien") ||
                   text.Contains("trang thai sao") ||
                   text.Contains("tinh trang sao") ||
                   text.Contains("don toi dau roi") ||
                   text.Contains("don den dau roi");
        }
        private static bool ShouldUseRecommendationRefinement(
            bool hasRecommendationContext,
            ParsedIntent effectiveIntent,
            string message)
        {
            if (!hasRecommendationContext)
                return false;
            if (LooksLikeRankingFromCurrentRecommendationList(message))
                return false;
            if (LooksLikeExplicitFreshRecommendationRequest(message, effectiveIntent))
                return false;
            if (ShouldForceDirectCompare(effectiveIntent) ||
     ShouldForceSearchFromIntent(effectiveIntent))
            {
                return false;
            }

            if (ShouldForceDirectProductLookup(effectiveIntent) &&
                !LooksLikeSoftPreferenceRefinement(message))
            {
                return false;
            }
            bool hasRefinementSignals =
                effectiveIntent.IsFollowUp ||
                !string.IsNullOrWhiteSpace(effectiveIntent.Brand) ||
                !string.IsNullOrWhiteSpace(effectiveIntent.Category) ||
                !string.IsNullOrWhiteSpace(effectiveIntent.Target) ||
                effectiveIntent.TargetPrice.HasValue ||
                effectiveIntent.PriceMin.HasValue ||
                effectiveIntent.PriceMax.HasValue ||
                effectiveIntent.ForWork ||
                effectiveIntent.ForSchool ||
                effectiveIntent.ForCity ||
                effectiveIntent.ForTour ||
                effectiveIntent.WantsFuelSaving ||
                effectiveIntent.WantsLargeStorage ||
                effectiveIntent.WantsEasyControl ||
                effectiveIntent.NeedsLowSeat ||
                effectiveIntent.PrefersMaleStyle ||
                effectiveIntent.PrefersFemaleStyle ||
                (effectiveIntent.RequestedStyles != null && effectiveIntent.RequestedStyles.Count > 0) ||
                (effectiveIntent.ExcludedBrands != null && effectiveIntent.ExcludedBrands.Count > 0) ||
                (effectiveIntent.ExcludedCategories != null && effectiveIntent.ExcludedCategories.Count > 0) ||
                LooksLikeAlternativeRecommendationRequest(message) ||
                LooksLikeSoftPreferenceRefinement(message);
            if (!hasRefinementSignals)
                return false;

            if (LooksLikeNewStandaloneRequest(message, effectiveIntent))
                return false;

            return true;
        }

        private static bool HasAnyNamedProducts(ParsedIntent? intent, int minimumCount)
        {
            if (intent?.MentionedProducts == null)
                return false;

            return intent.MentionedProducts
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count() >= minimumCount;
        }
        private static bool LooksLikeExplicitFreshRecommendationRequest(string message, ParsedIntent intent)
        {
            if (string.IsNullOrWhiteSpace(message) || intent == null)
                return false;

            var text = NormalizeText(message);

            bool hasFreshVerb =
                text.Contains("tu van") ||
                text.Contains("goi y") ||
                text.Contains("nen mua") ||
                text.Contains("chon xe") ||
                text.Contains("tim xe") ||
                text.Contains("muon mua") ||
                text.Contains("can xe");

            bool hasConstraint =
                !string.IsNullOrWhiteSpace(intent.Brand) ||
                !string.IsNullOrWhiteSpace(intent.Category) ||
                !string.IsNullOrWhiteSpace(intent.Target) ||
                intent.PriceMin.HasValue ||
                intent.PriceMax.HasValue ||
                intent.TargetPrice.HasValue ||
                intent.ForWork ||
                intent.ForSchool ||
                intent.ForCity ||
                intent.ForTour ||
                intent.WantsFuelSaving ||
                intent.WantsLargeStorage ||
                intent.WantsEasyControl ||
                intent.NeedsLowSeat ||
                intent.PrefersMaleStyle ||
                intent.PrefersFemaleStyle;

            bool hasReferenceSignal =
                text.Contains("con ") ||
                text.Contains("con nay") ||
                text.Contains("con do") ||
                text.Contains("mau nay") ||
                text.Contains("mau do") ||
                text.Contains("xe nay") ||
                text.Contains("xe do") ||
                text.Contains("thi sao") ||
                text.Contains("vay con") ||
                text.Contains("the con");

            return hasFreshVerb && hasConstraint && !hasReferenceSignal;
        }

        private static bool LooksLikeNewStandaloneRequest(string message, ParsedIntent intent)
        {
            if (string.IsNullOrWhiteSpace(message))
                return false;

            if (ShouldForceOrderLookup(intent) ||
                ShouldForceDirectCompare(intent) ||
                ShouldForceDirectProductLookup(intent) ||
                ShouldForceSearchFromIntent(intent))
            {
                return true;
            }

            if (LooksLikeExplicitFreshRecommendationRequest(message, intent))
                return true;

            var text = NormalizeText(message);

            bool hasRestartSignal =
                text.Contains("doi chu de") ||
                text.Contains("bo cai truoc") ||
                text.Contains("quay lai tu dau") ||
                text.Contains("reset") ||
                text.StartsWith("don hang") ||
                text.StartsWith("so sanh");

            return hasRestartSignal && !intent.IsFollowUp;
        }
        private static bool LooksLikeAlternativeRecommendationRequest(string message)
        {
            if (string.IsNullOrWhiteSpace(message))
                return false;

            var text = NormalizeText(message);

            bool asksOtherOption =
                ContainsAny(text,
                    "con xe nao",
                    "co xe nao",
                    "con mau nao",
                    "co mau nao",
                    "xe nao khac",
                    "mau nao khac",
                    "con nao khac",
                    "xe khac",
                    "mau khac",
                    "con khac",
                    "lua chon khac",
                    "phuong an khac")
                ||
                (
                    text.Contains("con") &&
                    (text.Contains("xe nao") || text.Contains("mau nao"))
                );

            bool asksCheaper =
                ContainsAny(text,
                    "re hon",
                    "mem hon",
                    "gia mem hon",
                    "gia thap hon",
                    "thap hon",
                    "it tien hon",
                    "tiet kiem hon",
                    "kinh te hon")
                ||
                Regex.IsMatch(text, @"r.\s*hon", RegexOptions.IgnoreCase);

            bool asksMoreExpensive =
                ContainsAny(text,
                    "dat hon",
                    "cao hon",
                    "gia cao hon",
                    "nhinh hon",
                    "nhich hon",
                    "xịn hon",
                    "xin hon",
                    "cao cap hon",
                    "nang cap hon",
                    "tot hon chut",
                    "len doi hon")
                ||
                Regex.IsMatch(text, @"d.\s*hon", RegexOptions.IgnoreCase) ||
                Regex.IsMatch(text, @"c.\s*hon", RegexOptions.IgnoreCase);

            return asksOtherOption && (asksCheaper || asksMoreExpensive);
        }
        private static bool LooksLikeExplicitCompareQuestion(string message, ParsedIntent intent)
        {
            if (string.IsNullOrWhiteSpace(message))
                return false;

            if (HasAnyNamedProducts(intent, minimumCount: 2))
                return true;

            var text = NormalizeText(message);
            if (LooksLikeAlternativeRecommendationRequest(message))
                return false;

            bool hasCompareMarker =
                text.Contains("so sanh") ||
                text.Contains("so voi") ||
                text.Contains("khac nhau") ||
                text.Contains("cai nao") ||
                text.Contains("xe nao") ||
                text.Contains("mau nao") ||
                text.Contains("on hon") ||
                text.Contains("tot hon") ||
                text.Contains("hop hon") ||
                text.Contains("hop nu") ||
text.Contains("hop nam") ||
text.Contains("phu hop cho nu") ||
text.Contains("phu hop cho nam") ||
                text.Contains("nhinh hon") ||
                text.Contains("re hon") ||
                text.Contains("dat hon") ||
                text.Contains("rong hon") ||
                text.Contains("thap hon") ||
                text.Contains("nhe hon");

            return hasCompareMarker;
        }

        private static bool IsShortComparePriceFollowUp(string message, ParsedIntent intent)
        {
            if (string.IsNullOrWhiteSpace(message))
                return false;

            var text = message.Trim().ToLowerInvariant();

            bool doesNotNameTwoNewProducts = !HasAnyNamedProducts(intent, minimumCount: 2);

            bool looksLikeShortPriceQuestion =
                text == "giá bao nhiêu" ||
                text == "gia bao nhieu" ||
                text == "bao nhiêu" ||
                text == "bao nhieu" ||
                text == "mức giá" ||
                text == "gia sao" ||
                text.Contains("giá bao nhiêu") ||
                text.Contains("gia bao nhieu");

            return doesNotNameTwoNewProducts && looksLikeShortPriceQuestion;
        }
        private static bool ShouldTreatExpandAsRefinement(ParsedIntent? intent, string message)
        {
            if (intent == null)
                return false;

            var text = (message ?? string.Empty).Trim().ToLowerInvariant();

            bool hasStructuredConstraint =
                !string.IsNullOrWhiteSpace(intent.Brand) ||
                !string.IsNullOrWhiteSpace(intent.Category) ||
                !string.IsNullOrWhiteSpace(intent.Target) ||
                intent.WantsFuelSaving ||
                intent.WantsLargeStorage ||
                intent.WantsEasyControl ||
                intent.NeedsLowSeat ||
                intent.ForWork ||
                intent.ForSchool ||
                intent.ForCity ||
                intent.ForTour ||
                intent.IsBrandSwitch;

            bool hasTextConstraint =
                text.Contains("honda") ||
                text.Contains("yamaha") ||
                text.Contains("suzuki") ||
                text.Contains("sym") ||
                text.Contains("piaggio") ||
                text.Contains("xe ga") ||
                text.Contains("xe số") ||
                text.Contains("xe so") ||
                text.Contains("cốp") ||
                text.Contains("cop") ||
                text.Contains("tiết kiệm xăng") ||
                text.Contains("tiet kiem xang") ||
                text.Contains("dễ đi") ||
                text.Contains("de di") ||
                text.Contains("dễ chống chân") ||
                text.Contains("de chong chan");

            return hasStructuredConstraint || hasTextConstraint;
        }
        private static bool LooksLikeOrdinalCompareRequest(string? message)
        {
            var text = NormalizeText(message);

            if (string.IsNullOrWhiteSpace(text))
                return false;

            bool hasCompareSignal =
     text.Contains("so sanh") ||
     text.Contains("so voi") ||
     text.Contains("doi chieu");

            if (!hasCompareSignal)
                return false;

            return
                text.Contains("2 xe dau") ||
                text.Contains("hai xe dau") ||
                text.Contains("2 mau dau") ||
                text.Contains("hai mau dau") ||
                text.Contains("2 con dau") ||
                text.Contains("hai con dau") ||
                text.Contains("xe dau voi xe cuoi") ||
text.Contains("xe dau va xe cuoi") ||
text.Contains("mau dau voi mau cuoi") ||
text.Contains("con dau voi con cuoi") ||
                text.Contains("xe thu") ||
                text.Contains("mau thu") ||
                text.Contains("con thu") ||

                text.Contains("xe so") ||
                text.Contains("mau so") ||
                text.Contains("con so") ||

                text.Contains("xe dau") ||
                text.Contains("mau dau") ||
                text.Contains("con dau") ||
                text.Contains("dau tien") ||

                text.Contains("xe cuoi") ||
                text.Contains("mau cuoi") ||
                text.Contains("con cuoi") ||
                text.Contains("cuoi") ||

                text.Contains("tat ca") ||
                text.Contains("ca 3") ||
                text.Contains("ca ba") ||
                text.Contains("het");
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
        private static void PrepareAlternativeRecommendationIntent(
    ParsedIntent intent,
    CustomerPreferenceProfile? profile)
        {
            if (intent == null)
                return;

            intent.IntentType = "recommend";
            intent.RouteFlow = ChatFlowType.Recommendation;
            intent.IsDirectCompare = false;
            intent.IsFollowUp = true;
            intent.FollowUpType = "alternative";
            intent.HasExpandRecommendationSignal = true;
            intent.HasNarrowRefinementSignal = false;
            intent.ComparisonFeature = "price";
            intent.ExcludePreviousProducts = true;

            intent.MentionedProducts?.Clear();

            if (profile?.LastComparedProducts != null)
            {
                foreach (var productName in profile.LastComparedProducts)
                {
                    if (!string.IsNullOrWhiteSpace(productName))
                        intent.ExcludedProducts.Add(productName.Trim());
                }
            }

            if (profile?.LastRecommendedProducts != null)
            {
                foreach (var productName in profile.LastRecommendedProducts)
                {
                    if (!string.IsNullOrWhiteSpace(productName))
                        intent.ExcludedProducts.Add(productName.Trim());
                }
            }
        }
        private static FlowRoutingResult RouteTo(
     string flowType,
     string reason,
     bool useRag = false,
     bool useAiFallback = false)
        {
            return new FlowRoutingResult
            {
                FlowType = flowType,
                ShouldUseDeterministicFlow = !useAiFallback,
                ShouldUseAiFallback = useAiFallback,
                ShouldUseRag = useRag,
                Reason = reason
            };
        }
        private static bool IsClearBaseRouting(FlowRoutingResult? routing)
        {
            if (routing == null)
                return false;

            if (string.IsNullOrWhiteSpace(routing.FlowType))
                return false;

            return !string.Equals(routing.FlowType, ChatFlowType.Unknown, StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsExplicitCompareRequest(string message, ParsedIntent? intent)
        {
            if (intent == null)
                return false;

            var text = NormalizeText(message);

            return intent.IsDirectCompare ||
                   string.Equals(intent.IntentType, "compare", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(intent.RouteFlow, ChatFlowType.Compare, StringComparison.OrdinalIgnoreCase) ||
                   text.Contains("so sanh") ||
                   text.Contains("so voi") ||
                   text.Contains("khac nhau") ||
                   text.Contains("uu nhuoc diem");
        }

        private static bool HasExclusionConstraint(ParsedIntent? intent)
        {
            if (intent == null)
                return false;

            return intent.ExcludedBrands.Any() ||
                   intent.ExcludedProducts.Any() ||
                   intent.ExcludedCategories.Any();
        }

        private static bool IsFreshRecommendationWithExclusion(ParsedIntent intent)
        {
            if (!HasExclusionConstraint(intent))
                return false;

            return string.Equals(intent.IntentType, "recommend", StringComparison.OrdinalIgnoreCase) ||
                   intent.IsOpenRecommendation ||
                   intent.HasFreshConsultationSignal ||
                   (
                       !intent.IsFollowUp &&
                       (
                           !string.IsNullOrWhiteSpace(intent.Brand) ||
                           !string.IsNullOrWhiteSpace(intent.Category) ||
                           !string.IsNullOrWhiteSpace(intent.Target) ||
                           intent.ForSchool ||
                           intent.ForWork ||
                           intent.ForCity ||
                           intent.ForTour ||
                           intent.PriceMin.HasValue ||
                           intent.PriceMax.HasValue ||
                           intent.TargetPrice.HasValue
                       )
                   );
        }

        private static void MarkAsRefinementExclude(ParsedIntent intent)
        {
            intent.IntentType = "refine";
            intent.IsFollowUp = true;
            intent.IsDirectCompare = false;
            intent.FollowUpType ??= "exclude";
        }

        private static void MarkAsFreshRecommendation(ParsedIntent intent)
        {
            intent.IntentType = "recommend";
            intent.IsFollowUp = false;
            intent.FollowUpType = null;
            intent.IsOpenRecommendation = true;
        }

        private static void ClearCompareContext(CustomerPreferenceProfile? profile)
        {
            if (profile == null)
                return;

            profile.HasActiveCompareContext = false;
            profile.LastComparedProducts?.Clear();
            profile.LastComparisonFeature = null;
        }
        private static bool IsProductCategoryQuestion(string message, ParsedIntent? intent)
        {
            var text = NormalizeText(message);

            bool asksCategory =
                text.Contains("co phai") &&
                (
                    text.Contains("xe ga") ||
                    text.Contains("tay ga") ||
                    text.Contains("xe so") ||
                    text.Contains("con tay")
                );

            bool hasProduct =
                intent?.MentionedProducts != null &&
                intent.MentionedProducts.Any(x => !string.IsNullOrWhiteSpace(x));

            bool hasReference =
                text.Contains("xe nay") ||
                text.Contains("mau nay") ||
                text.Contains("con nay") ||
                text.Contains("xe do") ||
                text.Contains("mau do");

            return asksCategory && (hasProduct || hasReference);
        }
        private static bool LooksLikeBareExclusionMessage(ParsedIntent? intent)
        {
            if (intent == null)
                return false;

            bool hasExclusion =
                intent.ExcludedBrands.Any() ||
                intent.ExcludedProducts.Any() ||
                intent.ExcludedCategories.Any();

            if (!hasExclusion)
                return false;

            bool hasNewRecommendationSignal =
                string.Equals(intent.IntentType, "recommend", StringComparison.OrdinalIgnoreCase) ||
                intent.IsOpenRecommendation ||
                intent.HasFreshConsultationSignal ||
                !string.IsNullOrWhiteSpace(intent.Brand) ||
                !string.IsNullOrWhiteSpace(intent.Category) ||
                !string.IsNullOrWhiteSpace(intent.Target) ||
                intent.PriceMin.HasValue ||
                intent.PriceMax.HasValue ||
                intent.TargetPrice.HasValue;

            bool hasNamedCompareTargets =
                intent.MentionedProducts != null &&
                intent.MentionedProducts.Count >= 2;

            return !hasNewRecommendationSignal && !hasNamedCompareTargets;
        }
        private static bool LooksLikeCategoryRefinement(string message, ParsedIntent intent)
        {
            var text = NormalizeText(message);

            bool hasCategory =
                !string.IsNullOrWhiteSpace(intent.Category) ||
                text.Contains("xe ga") ||
                text.Contains("tay ga") ||
                text.Contains("xe so") ||
                text.Contains("con tay");

            bool hasNamedProducts =
                intent.MentionedProducts != null &&
                intent.MentionedProducts.Any(x => !string.IsNullOrWhiteSpace(x));

            return hasCategory && !hasNamedProducts;
        }
        private static bool LooksLikePolicyQuestion(string message, ParsedIntent? intent)
        {
            var text = NormalizeText(message);

            if (string.IsNullOrWhiteSpace(text))
                return false;

            // Không cướp flow đơn hàng
            if (ShouldForceOrderLookup(intent))
                return false;

            bool hasPolicyKeyword =
                text.Contains("tra gop") ||
                text.Contains("gop") ||
                text.Contains("bao hanh") ||
                text.Contains("bao duong") ||
                text.Contains("doi tra") ||
                text.Contains("doi xe") ||
                text.Contains("giao hang") ||
                text.Contains("van chuyen") ||
                text.Contains("dat coc") ||
                text.Contains("coc") ||
                text.Contains("giay to") ||
                text.Contains("dang ky xe") ||
                text.Contains("bien so") ||
                text.Contains("mua online") ||
                text.Contains("thanh toan") ||
                text.Contains("chuyen khoan") ||
                text.Contains("lai thu") ||
                text.Contains("thu cu doi moi") ||
                text.Contains("ho so") ||
text.Contains("thu tuc") ||
text.Contains("can gi") ||
text.Contains("di mua xe") ||
text.Contains("khi di mua xe") ||
text.Contains("khi mua xe") ||
                text.Contains("cuu ho") ||
                text.Contains("khuyen mai");

            bool asksInfo =
                text.Contains("nhu nao") ||
                text.Contains("the nao") ||
                text.Contains("ra sao") ||
                text.Contains("bao lau") ||
                text.Contains("may thang") ||
                text.Contains("bao nhieu") ||
                text.Contains("can gi") ||
                text.Contains("thu tuc") ||
                text.Contains("chinh sach") ||
                text.Contains("co khong") ||
                text.Contains("duoc khong");

            bool purchaseDocumentQuestion =
    (text.Contains("giay to") || text.Contains("ho so") || text.Contains("thu tuc") || text.Contains("can gi")) &&
    (text.Contains("mua xe") || text.Contains("di mua xe") || text.Contains("khi mua xe") || text.Contains("lay xe"));

            return purchaseDocumentQuestion || (hasPolicyKeyword && asksInfo);
        }
        private static bool LooksLikePickOneRequest(string message)
        {
            var text = NormalizeText(message);

            return
                text.Contains("chon 1") ||
                text.Contains("chon mot") ||
                text.Contains("lay 1") ||
                text.Contains("lay mot") ||
                text.Contains("chot 1") ||
                text.Contains("chot mot") ||
                text.Contains("chon xe") ||
                text.Contains("chot xe") ||
                text.Contains("chon giup");
        }
        private static bool ShouldRouteToRagPolicy(ParsedIntent intent, string message)
        {
            if (intent == null)
                return false;

            if (ShouldForceOrderLookup(intent))
                return false;

            bool policyIntent =
                string.Equals(intent.IntentType, "policy", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(intent.IntentType, "faq", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(intent.IntentType, "rag_policy", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(intent.RouteFlow, ChatFlowType.RagPolicy, StringComparison.OrdinalIgnoreCase);

            if (policyIntent)
                return true;

            // fallback cũ, giữ để bắt các câu parser chưa hiểu
            return LooksLikePolicyQuestion(message, intent);
        }
        private static bool LooksLikeBudgetExpansion(string text)
        {
            text = NormalizeText(text);

            bool hasExpandSignal =
                text.Contains("cao hon") ||
                text.Contains("dat hon") ||
                text.Contains("them chut") ||
                text.Contains("them mot chut") ||
                text.Contains("hon mot chut") ||
                text.Contains("noi ngan sach") ||
                text.Contains("noi them") ||
                text.Contains("tang ngan sach") ||
                text.Contains("len chut") ||
                text.Contains("len mot chut");

            bool hasBudgetWord =
                text.Contains("gia") ||
                text.Contains("ngan sach") ||
                text.Contains("tien") ||
                text.Contains("trieu");

            bool softBudgetFollowUp =
                text.Contains("cung duoc") ||
                text.Contains("cung dc") ||
                text.Contains("cung duoc");

            return hasExpandSignal && (hasBudgetWord || softBudgetFollowUp);
        }
        private static void ResolveOrdinalProductsIfNeeded(
            ParsedIntent intent,
            CustomerPreferenceProfile profile,
            string message)
        {
            if (intent == null || profile == null)
                return;

            var source =
                profile.LastRecommendedProducts?.Count > 0 ? profile.LastRecommendedProducts :
                profile.CurrentRecommendedProducts?.Count > 0 ? profile.CurrentRecommendedProducts :
                profile.BaseRecommendedProducts?.Count > 0 ? profile.BaseRecommendedProducts :
                new List<string>();

            if (source.Count == 0)
                return;

            var text = NormalizeText(message);
            var resolved = new List<string>();

            void AddIfValid(int index)
            {
                if (index >= 0 && index < source.Count)
                    resolved.Add(source[index]);
            }

            int ToIndex(string token)
            {
                token = NormalizeText(token);

                return token switch
                {
                    "1" or "nhat" => 0,
                    "2" or "hai" => 1,
                    "3" or "ba" => 2,
                    "4" or "tu" or "bon" => 3,
                    "5" or "nam" => 4,
                    "6" or "sau" => 5,
                    "7" or "bay" => 6,
                    "8" or "tam" => 7,
                    "9" or "chin" => 8,
                    "10" or "muoi" => 9,
                    _ => -1
                };
            }

            // Handle "2 xe dau" / "hai xe dau" - first two items
            if (text.Contains("2 xe dau") ||
                text.Contains("hai xe dau") ||
                text.Contains("2 mau dau") ||
                text.Contains("hai mau dau"))
            {
                AddIfValid(0);
                AddIfValid(1);
            }

            // Handle "xe cuoi" / "xe cuoi cung" - last item
            if (ContainsAny(text, "xe cuoi", "xe cuoi cung", "xe cuoi cùng", "mau cuoi", "con cuoi", "cuoi cung"))
            {
                AddIfValid(source.Count - 1);
            }

            // Handle "xe giua" - middle item(s)
            if (ContainsAny(text, "xe giua", "xe giữa", "mau giua", "con giua"))
            {
                int mid = (source.Count - 1) / 2;
                AddIfValid(mid);
                if (source.Count % 2 == 0)
                    AddIfValid(mid + 1);
            }

            if (ContainsAny(text, "xe dau", "xe dau tien", "mau dau tien", "con dau tien", "dau tien"))
            {
                AddIfValid(0);
            }

            var matches = Regex.Matches(
                text,
                @"(?:xe|mau|con)?\s*(?:thu|so)\s*(\d+)",
                RegexOptions.IgnoreCase);

            foreach (Match m in matches)
            {
                var index = ToIndex(m.Groups[1].Value);
                AddIfValid(index);
            }

            var wordIndexes = new Dictionary<string, int>
            {
                ["mot"] = 1,
                ["hai"] = 2,
                ["ba"] = 3,
                ["bon"] = 4,
                ["tu"] = 4,
                ["nam"] = 5,
                ["sau"] = 6,
                ["bay"] = 7,
                ["tam"] = 8,
                ["chin"] = 9,
                ["muoi"] = 10
            };

            foreach (var (word, oneBasedIndex) in wordIndexes)
            {
                if (Regex.IsMatch(
                        text,
                        $@"(?:xe|mau|con)?\s*(?:thu|so)\s+{word}\b",
                        RegexOptions.IgnoreCase))
                {
                    AddIfValid(oneBasedIndex - 1);
                }
            }
            foreach (var p in resolved.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!intent.MentionedProducts.Contains(p, StringComparer.OrdinalIgnoreCase))
                    intent.MentionedProducts.Add(p);
            }
        }        private static bool LooksLikeCompareFeatureWithinRecommendation(string message, ParsedIntent intent)
        {
            if (LooksLikeAlternativeRecommendationRequest(message))
                return false;
            var text = NormalizeText(message);

            bool asksWhich =
                text.Contains("xe nao") ||
                text.Contains("mau nao") ||
                text.Contains("con nao") ||
                text.Contains("cai nao");

            bool hasFeature =
                text.Contains("tiet kiem xang") ||
                text.Contains("it hao xang") ||
                text.Contains("ben hon") ||
                text.Contains("bền hơn") ||
                text.Contains("de di hon") ||
                text.Contains("dễ đi hơn") ||
                text.Contains("re hon") ||
                text.Contains("rẻ hơn") ||
                text.Contains("tot hon") ||
                text.Contains("tốt hơn") ||
                !string.IsNullOrWhiteSpace(intent.ComparisonFeature);

            if (text.Contains("tiet kiem xang") || text.Contains("it hao xang"))
                intent.ComparisonFeature ??= "fuel_saving";

            if (text.Contains("ben hon") || text.Contains("bền hơn"))
                intent.ComparisonFeature ??= "durability";

            return asksWhich && hasFeature;
        }
        private static bool ExcludedBrandNotInCurrentRecommendation(
    ParsedIntent intent,
    CustomerPreferenceProfile profile)
        {
            if (intent?.ExcludedBrands == null || intent.ExcludedBrands.Count == 0 || profile == null)
                return false;

            var currentProducts = new List<string>();

            if (profile.CurrentRecommendedProducts != null)
                currentProducts.AddRange(profile.CurrentRecommendedProducts);

            if (currentProducts.Count == 0 && profile.LastRecommendedProducts != null)
                currentProducts.AddRange(profile.LastRecommendedProducts);

            if (currentProducts.Count == 0 && profile.BaseRecommendedProducts != null)
                currentProducts.AddRange(profile.BaseRecommendedProducts);

            if (currentProducts.Count == 0)
                return false;

            foreach (var excludedBrand in intent.ExcludedBrands)
            {
                if (currentProducts.Any(p =>
                    !string.IsNullOrWhiteSpace(p) &&
                    p.Contains(excludedBrand, StringComparison.OrdinalIgnoreCase)))
                {
                    return false;
                }
            }

            return true;
        }
        private static bool LooksLikeBareCompareCurrentListRequest(string message)
        {
            var text = NormalizeText(message);

            return text == "so sanh" ||
                   text == "so sanh di" ||
                   text == "so sanh tiep" ||
                   text == "compare";
        }
        private static bool LooksLikeSoftPreferenceRefinement(string message)
        {
            var text = NormalizeText(message);

            return ContainsAny(text,
                "dep hon",
                "xe dep hon",
                "dep chut",
                "dep hon chut",
                "thoi trang hon",
                "nu tinh hon",
                "nam tinh hon",
                "manh hon",
                "khoe hon",
                "may khoe hon",
                "may khoe",
                "boc hon",
                "em hon",
                "may em hon",
                "it hao xang hon",
                "tiet kiem hon",
                "tiet kiem xang hon",
                "cop rong hon",
                "rong hon",
                "de di hon",
                "de lai hon",
                "de chong chan hon",
                "cao cap hon",
                "xin hon",
                "ngau hon",
                "uu tien re",
"muon re",
"re",
"gia re",
"gia mem",
"mem tien",
"tiet kiem chi phi",
"kinh te hon",
"cao hon chut",
"cao hon mot chut",
"gia cao hon",
"nhich len",
"nang len",
"tam cao hon",
"giu tieu chi cu",
"van giu tieu chi cu");
        }
        private static bool LooksLikeCompareWithOneExplicitProduct(
    string message,
    ParsedIntent? intent,
    CustomerPreferenceProfile? profile)
        {
            if (intent?.MentionedProducts == null || profile == null)
                return false;

            var mentioned = intent.MentionedProducts
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (mentioned.Count != 1)
                return false;

            var text = NormalizeText(message);

            bool hasCompareSignal =
                text.Contains("so sanh") ||
                text.Contains("so voi") ||
                text.StartsWith("voi ") ||
                text.Contains(" voi ") ||
                text.Contains("khac gi") ||
                text.Contains("hon ") ||
                text.Contains("tot hon") ||
                text.Contains("re hon") ||
                text.Contains("dat hon");

            if (!hasCompareSignal)
                return false;

            var lastLookup = FirstNonEmpty(
                profile.LastResolvedProductName,
                profile.LastLookupProductName);

            if (string.IsNullOrWhiteSpace(lastLookup))
                return false;

            return !string.Equals(
                NormalizeText(lastLookup),
                NormalizeText(mentioned[0]),
                StringComparison.OrdinalIgnoreCase);
        }
        private static string? FirstNonEmpty(params string?[] values)
        {
            return values.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
        }
        private static bool LooksLikeRecommendationRefinementText(string message)
        {
            var text = NormalizeText(message);

            return text.Contains("re hon") ||
                   text.Contains("mem hon") ||
                   text.Contains("gia thap hon") ||
                   text.Contains("thap hon") ||
                   text.Contains("tiet kiem xang") ||
                   text.Contains("it hao xang") ||
                   text.Contains("khong thich") ||
                   text.Contains("khong lay") ||
                   text.Contains("bo honda") ||
                   text.Contains("loai honda") ||
                   text.Contains("hang khac") ||
                   text.Contains("xe khac") ||
                   text.Contains("mau khac") ||
                   text.Contains("con khac") ||
                   text.Contains("may khoe") ||
                   text.Contains("may manh") ||
                   text.Contains("boc hon") ||
                   text.Contains("di xa") ||
                   text.Contains("loai xe yeu") ||
                   text.Contains("bo xe yeu");
        }
        private static bool LooksLikeRecommendationDecisionQuestion(string message)
        {
            var text = NormalizeText(message);

            return text.Contains("dang mua") ||
                   text.Contains("dang mua nhat") ||
                   text.Contains("nen chon") ||
                   text.Contains("nen mua") ||
                   text.Contains("phu hop nhat") ||
                   text.Contains("chon giup") ||
                   text.Contains("chon 1") ||
                   text.Contains("chon mot") ||
                   text.Contains("chot 1") ||
                   text.Contains("chot mot") ||
                   text.Contains("xe nao tot nhat") ||
                   text.Contains("xe nao on nhat") ||
                   text.Contains("mau nao tot nhat");
        }
        private static bool LooksLikeSpecificProductConsultRequest(string message, ParsedIntent intent)
        {
            var text = NormalizeText(message);

            if (intent?.MentionedProducts == null)
                return false;

            bool hasExactlyOneProduct =
                intent.MentionedProducts.Count(x => !string.IsNullOrWhiteSpace(x)) == 1;

            if (!hasExactlyOneProduct)
                return false;

            bool hasConsultCue =
                ContainsAny(text,
                    "tu van",
                    "goi y ve",
                    "danh gia",
                    "review",
                    "co nen mua",
                    "nen mua",
                    "xe nay the nao",
                    "mau nay the nao");

            bool asksAlternative =
                ContainsAny(text,
                    "mau khac",
                    "xe khac",
                    "con khac",
                    "hang khac",
                    "tu van khac",
                    "goi y mau khac");

            return hasConsultCue && !asksAlternative;
        }
        private static bool LooksLikeRankingFromCurrentRecommendationList(string message)
        {
            if (LooksLikeAlternativeRecommendationRequest(message))
                return false;
            var text = NormalizeText(message);

            return
                text.Contains("re nhat") ||
                text.Contains("re hon") ||
                text.Contains("xe nao re") ||
                text.Contains("mau nao re") ||
                text.Contains("chon xe re") ||

                text.Contains("de di nhat") ||
                text.Contains("de chong chan nhat") ||
                text.Contains("de kiem soat nhat") ||
                text.Contains("xe nao de di") ||
                text.Contains("mau nao de di") ||

                text.Contains("tiet kiem xang nhat") ||
                text.Contains("hao xang it nhat") ||
                text.Contains("it hao xang nhat") ||
                text.Contains("xe nao tiet kiem xang") ||
                text.Contains("mau nao tiet kiem xang") ||

                text.Contains("may khoe nhat") ||
                text.Contains("dong co khoe nhat") ||
                text.Contains("xe nao khoe") ||

                text.Contains("phu hop nhat") ||
                text.Contains("hop nhat") ||
                text.Contains("chon mau phu hop") ||
                text.Contains("chon xe phu hop")||
                text.Contains("xe nao may khoe") ||

text.Contains("mau nao may khoe") ||
text.Contains("con nao may khoe") ||
text.Contains("xe nao dong co khoe") ||
text.Contains("may khoe nhat") ||
text.Contains("dong co khoe nhat") ||
text.Contains("manh nhat") ||
text.Contains("boc nhat");
        }
        private static bool LooksLikePricePreference(string message)
        {
            var text = NormalizeText(message);

            return ContainsAny(text,
                "re hon",
                "mem hon",
                "gia mem hon",
                "gia thap hon",
                "thap hon",
                "it tien hon",
                "tiet kiem hon",
                "kinh te hon",
                "dat hon",
                "cao hon",
                "gia cao hon",
                "nhich hon",
                "nhinh hon",
                "cao cap hon",
                "nang cap hon");
        }
        private static string ResolveRankingType(string message)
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
     text.Contains("manh nhat") ||
     text.Contains("boc nhat"))
                return "engine_strength";

            return "best_fit";
        }

    }
    }
