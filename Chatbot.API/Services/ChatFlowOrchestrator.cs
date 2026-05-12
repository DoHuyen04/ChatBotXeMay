using System;
using System.Diagnostics;
using Chatbot.API.Helpers;
using Chatbot.API.Models.Chat;
using Chatbot.API.Models.Intent;
using Chatbot.API.Models.Requests;
using Chatbot.API.Models.Responses;
using Chatbot.API.Services.Conversation;
using Chatbot.API.Services.Interfaces;
using System.Linq;
using Microsoft.Extensions.Logging;
using static Chatbot.API.Models.Intent.ParsedIntent;
using Chatbot.API.Models.Rag;
using System.Text.RegularExpressions;
namespace Chatbot.API.Services
{
    public class ChatFlowOrchestrator : IChatFlowOrchestrator
    {
        private readonly ILogger<ChatFlowOrchestrator> _logger;
        private readonly IClarificationStateService _clarificationStateService;
        private readonly IQueryNormalizationService _queryNormalizationService;
        private readonly IConversationPreferenceService _conversationPreferenceService;
        private readonly ISemanticParserService _semanticParserService;
        private readonly IPriceIntentParser _priceIntentParser;
        private readonly IIntentParserService _intentParserService;
        private readonly ILLMIntentUnderstandingService _llmIntentUnderstandingService;
        private readonly IChatFlowRouter _chatFlowRouter;
        private readonly IFlowDecisionService _flowDecisionService;
        private readonly IProductLookupFlowService _productLookupFlowService;
        private readonly IProductSearchFlowService _productSearchFlowService;
        private readonly IRefinementService _refinementService;
        private readonly ICompareService _compareService;
        private readonly IOpenAIService _openAIService;
        private readonly IRecommendationFlowService _recommendationFlowService;
        private readonly IServiceInfoFlowService _serviceInfoFlowService;
        private readonly IOrderLookupFlowService _orderLookupFlowService;
        private readonly IConversationStateService _conversationStateService;
        private readonly ITurnContextBuilder _turnContextBuilder;
        private readonly IRecommendationFollowUpService _recommendationFollowUpService;
        private readonly IRagService _ragService;
        private readonly IIntentRecoveryService _intentRecoveryService;
        
        public ChatFlowOrchestrator(
    ILogger<ChatFlowOrchestrator> logger,
    IClarificationStateService clarificationStateService,
    IQueryNormalizationService queryNormalizationService,
    IConversationPreferenceService conversationPreferenceService,
    ISemanticParserService semanticParserService,
    IPriceIntentParser priceIntentParser,
    IIntentParserService intentParserService,
    ILLMIntentUnderstandingService llmIntentUnderstandingService,
    IChatFlowRouter chatFlowRouter,
    IFlowDecisionService flowDecisionService,
    IProductLookupFlowService productLookupFlowService,
    IProductSearchFlowService productSearchFlowService,
    IRefinementService refinementService,
    ICompareService compareService,
    IRecommendationFlowService recommendationFlowService,
    IServiceInfoFlowService serviceInfoFlowService,
    IOrderLookupFlowService orderLookupFlowService,
    IOpenAIService openAIService,
    IConversationStateService conversationStateService,
    IRecommendationFollowUpService recommendationFollowUpService,
    ITurnContextBuilder turnContextBuilder,
    IRagService ragService,
    IIntentRecoveryService intentRecoveryService)
        {
            _logger = logger;
            _clarificationStateService = clarificationStateService;
            _queryNormalizationService = queryNormalizationService;
            _conversationPreferenceService = conversationPreferenceService;
            _semanticParserService = semanticParserService;
            _priceIntentParser = priceIntentParser;
            _intentParserService = intentParserService;
            _llmIntentUnderstandingService = llmIntentUnderstandingService;
            _chatFlowRouter = chatFlowRouter;
            _flowDecisionService = flowDecisionService;
            _productLookupFlowService = productLookupFlowService;
            _productSearchFlowService = productSearchFlowService;
            _refinementService = refinementService;
            _compareService = compareService;
            _recommendationFlowService = recommendationFlowService;
            _serviceInfoFlowService = serviceInfoFlowService;
            _orderLookupFlowService = orderLookupFlowService;
            _openAIService = openAIService;
            _conversationStateService = conversationStateService;
            _recommendationFollowUpService = recommendationFollowUpService;
            _turnContextBuilder = turnContextBuilder;
            _ragService = ragService;
            _intentRecoveryService = intentRecoveryService;

        }

        public async Task<ChatResponse> HandleAsync(ChatRequest request)
        {
            var stopwatch = Stopwatch.StartNew();

            try
            {
                if (request == null)
                    throw new ArgumentNullException(nameof(request));
                NormalizeRequestMetadata(request);
                var conversationId = string.IsNullOrWhiteSpace(request.ConversationId)
                    ? Guid.NewGuid().ToString()
                    : request.ConversationId.Trim();

                request.ConversationId = conversationId;
                if (IsResetCommand(request.Message))
                {
                    _clarificationStateService.Clear(conversationId);
                    await _conversationPreferenceService.ClearAsync(conversationId);
                    await _conversationStateService.ClearAsync(conversationId);

                    return new ChatResponse
                    {
                        Success = true,
                        UsedAI = false,
                        ConversationId = conversationId,
                        ElapsedMs = stopwatch.ElapsedMilliseconds,
                        Reply = "Mình đã reset cuộc hội thoại. Bạn có thể bắt đầu lại nhé!"
                    };
                }
                var pendingResult = await TryHandlePendingClarificationAsync(
     request,
     conversationId,
     stopwatch.ElapsedMilliseconds);

                if (pendingResult.Handled)
                {
                    return pendingResult.Response!;
                }

                var context = await BuildContextAsync(request);

                var response = await ExecuteFlowAsync(context);

                response.ConversationId ??= context.ConversationId;
                response.ElapsedMs = stopwatch.ElapsedMilliseconds;

                await PersistConversationStateAsync(context, response);

                return response;
            }
            catch (ClarificationRequiredException ex)
            {
                return new ChatResponse
                {
                    Success = true,
                    UsedAI = false,
                    ConversationId = request?.ConversationId,
                    ElapsedMs = stopwatch.ElapsedMilliseconds,
                    Reply = ex.Message
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "ChatFlowOrchestrator failed.");

                return new ChatResponse
                {
                    Success = false,
                    UsedAI = false,
                    ElapsedMs = stopwatch.ElapsedMilliseconds,
                    Reply = "Xin lỗi, hệ thống đang gặp lỗi tạm thời.",
                    ErrorMessage = "orchestrator_error"
                };
            }
        }

        private async Task<ChatOrchestrationContext> BuildContextAsync(ChatRequest request)
        {
            if (request == null)
                throw new ArgumentNullException(nameof(request));
            if (string.IsNullOrWhiteSpace(request.Message))
                throw new ArgumentException("Message không được để trống.", nameof(request));

            var conversationId = string.IsNullOrWhiteSpace(request.ConversationId)
                ? Guid.NewGuid().ToString()
                : request.ConversationId.Trim();

            request.ConversationId = conversationId;

            var originalMessage = request.Message.Trim();

            var state = await _conversationStateService.GetAsync(
                conversationId,
                request.Channel,
                request.UserId);

            var existingProfile = await _conversationPreferenceService.GetAsync(conversationId)
                      ?? new CustomerPreferenceProfile();
            HydrateProfileFromState(existingProfile, state);

            var normalizedMessage = NormalizeMessageOrThrowClarification(
                conversationId,
                originalMessage);
            if (LooksLikeBudgetExpansionAmbiguousAfterCompare(normalizedMessage, existingProfile))
            {
                var clarificationIntent = new ParsedIntent
                {
                    IntentType = "clarification",
                    IsFollowUp = true
                };
                return new ChatOrchestrationContext
                {
                    Request = request,
                    ConversationId = conversationId,
                    OriginalMessage = originalMessage,
                    NormalizedMessage = normalizedMessage,
                    ExistingProfile = existingProfile,
                    State = state,
                    ParsedIntent = clarificationIntent,
                    EffectiveIntent = clarificationIntent,
                    BaseRouting = new FlowRoutingResult
                    {
                        FlowType = ChatFlowType.Unknown,
                        Reason = "Ambiguous budget expansion while compare context is active"
                    },
                    FinalRouting = new FlowRoutingResult
                    {
                        FlowType = ChatFlowType.Unknown,
                        Reason = "Ambiguous budget expansion while compare context is active",
                        ShouldUseAiFallback = false
                    }
                };
            }
            var parsedIntent = await ParseIntentAsync(normalizedMessage, existingProfile);
            bool isRankingFromCurrentList =
      existingProfile.HasActiveRecommendationContext &&
      LooksLikeRankingFromCurrentRecommendationList(normalizedMessage);

            bool isSoftRecommendationRefinement =
                existingProfile.HasActiveRecommendationContext &&
                !existingProfile.HasActiveCompareContext &&
                !HasStrongLookupContext(existingProfile) &&
                !isRankingFromCurrentList &&
                LooksLikeSoftPreferenceRefinement(normalizedMessage);

            if (isSoftRecommendationRefinement)
            {
                parsedIntent.IntentType = "refine";
                parsedIntent.RouteFlow = ChatFlowType.Refinement;
                parsedIntent.IsFollowUp = true;
                parsedIntent.FollowUpType = "soft_preference";
                parsedIntent.KeepConstraints = true;
                parsedIntent.HasNarrowRefinementSignal = true;
                parsedIntent.HasFreshConsultationSignal = false;
                parsedIntent.IsOpenRecommendation = false;

                parsedIntent.IsDirectProductLookup = false;
                parsedIntent.IsProductSearch = false;
                parsedIntent.LookupField = null;
            }
            SemanticResult? semanticResult = null;

            bool isOrdinalCompareIntent =
     string.Equals(parsedIntent.IntentType, "compare", StringComparison.OrdinalIgnoreCase) &&
     LooksLikeOrdinalCompareRequest(normalizedMessage);

            if (!isOrdinalCompareIntent &&
                ShouldCallSemanticParser(normalizedMessage, parsedIntent, existingProfile))
            {
                semanticResult = await _semanticParserService.ParseAsync(originalMessage, existingProfile);
                ApplySemanticPolicyUnderstanding(parsedIntent, semanticResult);
            }

            _intentRecoveryService.Recover(
                normalizedMessage,
                parsedIntent,
                existingProfile);
            var isStrongStandaloneIntent = IsStrongStandaloneIntent(parsedIntent);
            bool isFreshBrandOnlyRequestByText =
    IsFreshBrandOnlyRequestByText(normalizedMessage, parsedIntent);

            if (isFreshBrandOnlyRequestByText)
            {
                ResetOldRecommendationConstraintsForFreshBrandOnly(parsedIntent);
            }
            if (!IsProductLookupIntent(parsedIntent) &&
      IsExplicitProductSearchRequest(normalizedMessage, parsedIntent))
            {
                NormalizeExplicitProductSearchIntent(normalizedMessage, parsedIntent, existingProfile);
            }
            var isFreshRecommendationByCurrentMessage =
    !isStrongStandaloneIntent &&
    !isSoftRecommendationRefinement &&
    !isRankingFromCurrentList &&
    IsFreshRecommendationRequest(normalizedMessage, parsedIntent);
            if (isFreshRecommendationByCurrentMessage &&
    !MessageHasExplicitPrice(normalizedMessage))
            {
                parsedIntent.PriceMin = null;
                parsedIntent.PriceMax = null;
                parsedIntent.TargetPrice = null;
                parsedIntent.FilterType = PriceFilterType.None;
            }
            if (isFreshRecommendationByCurrentMessage &&
    MessageHasExplicitCategory(normalizedMessage) &&
    !MessageHasExplicitPrice(normalizedMessage))
            {
                parsedIntent.PriceMin = null;
                parsedIntent.PriceMax = null;
                parsedIntent.TargetPrice = null;
                parsedIntent.FilterType = PriceFilterType.None;
            }
            if (isFreshRecommendationByCurrentMessage)
            {
                if (!MessageMentionsWork(normalizedMessage))
                    parsedIntent.ForWork = false;

                if (!MessageMentionsSchool(normalizedMessage))
                    parsedIntent.ForSchool = false;

                if (!MessageMentionsFuelSaving(normalizedMessage))
                    parsedIntent.WantsFuelSaving = false;

                if (!MessageMentionsLargeStorage(normalizedMessage))
                    parsedIntent.WantsLargeStorage = false;

                if (!MessageMentionsEasyControl(normalizedMessage))
                {
                    parsedIntent.WantsEasyControl = false;
                    parsedIntent.NeedsLowSeat = false;
                }
            }
            if (ShouldRecoverPriceFollowUp(normalizedMessage, parsedIntent, existingProfile))
            {
                parsedIntent.IsOutOfScope = false;
                parsedIntent.IsNoise = false;
                parsedIntent.IntentType = "refine";
                parsedIntent.IsFollowUp = true;
                parsedIntent.HasNarrowRefinementSignal = true;

                ApplyPriceIntent(parsedIntent, normalizedMessage);
            }
            if (!isStrongStandaloneIntent &&
      !isRankingFromCurrentList &&
      MessageAsksForCheaperOption(normalizedMessage) &&
      existingProfile.HasActiveRecommendationContext)
            {
                parsedIntent.IsOutOfScope = false;
                parsedIntent.IsNoise = false;
                parsedIntent.IntentType = "refine";
                parsedIntent.IsFollowUp = true;
                parsedIntent.HasNarrowRefinementSignal = true;
                parsedIntent.ComparisonFeature = "price";
            }
            var turnContext = await _turnContextBuilder.BuildAsync(
     conversationId,
     normalizedMessage,
     parsedIntent,
     existingProfile,
     state);

            var effectiveIntent = turnContext.EffectiveIntent ?? parsedIntent;
            if (string.Equals(parsedIntent.FollowUpType, "pick_best", StringComparison.OrdinalIgnoreCase))
            {
                effectiveIntent = parsedIntent.Clone();

                effectiveIntent.IntentType = "followup";
                effectiveIntent.RouteFlow = ChatFlowType.RecommendationFollowUp;
                effectiveIntent.FollowUpType = "pick_best";
                effectiveIntent.IsFollowUp = true;

                effectiveIntent.IsDirectProductLookup = false;
                effectiveIntent.LookupField = null;
                effectiveIntent.LookupTargetType = null;

                effectiveIntent.IsProductSearch = false;
                effectiveIntent.IsOpenRecommendation = false;
            }
            if (isSoftRecommendationRefinement)
            {
                effectiveIntent = parsedIntent.Clone();

                effectiveIntent.IntentType = "refine";
                effectiveIntent.RouteFlow = ChatFlowType.Refinement;
                effectiveIntent.IsFollowUp = true;
                effectiveIntent.FollowUpType = "soft_preference";
                effectiveIntent.KeepConstraints = true;
                effectiveIntent.HasNarrowRefinementSignal = true;
                effectiveIntent.HasFreshConsultationSignal = false;
                effectiveIntent.IsOpenRecommendation = false;

                effectiveIntent.IsDirectProductLookup = false;
                effectiveIntent.IsProductSearch = false;
                effectiveIntent.LookupField = null;
            }
            bool shouldKeepCompareFollowUp =
     existingProfile.HasActiveCompareContext &&
     existingProfile.LastComparedProducts != null &&
     existingProfile.LastComparedProducts.Count >= 2 &&
     !LooksLikeRelativeAlternativeRequest(normalizedMessage) &&
     LooksLikeCompareFollowUpInActiveCompareContext(normalizedMessage, parsedIntent);
            if (shouldKeepCompareFollowUp)
            {
                effectiveIntent = parsedIntent.Clone();

                effectiveIntent.IntentType = "compare";
                effectiveIntent.RouteFlow = ChatFlowType.Compare;
                effectiveIntent.IsDirectCompare = true;
                effectiveIntent.IsDirectProductLookup = false;
                effectiveIntent.IsProductSearch = false;
                effectiveIntent.IsOpenRecommendation = false;
                effectiveIntent.IsFollowUp = true;
                effectiveIntent.FollowUpType = "compare_feature";
                effectiveIntent.LookupField = null;

                effectiveIntent.MentionedProducts = existingProfile.LastComparedProducts
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Take(2)
                    .ToList();

                effectiveIntent.ComparisonFeature ??= DetectSimpleCompareFeature(normalizedMessage);
            }
            else if (!isSoftRecommendationRefinement && IsProductLookupIntent(parsedIntent))
            {
                effectiveIntent = parsedIntent.Clone();
                effectiveIntent.IntentType = "product_lookup";
                effectiveIntent.RouteFlow = ChatFlowType.ProductLookup;
                effectiveIntent.IsDirectProductLookup = true;
                effectiveIntent.IsProductSearch = false;
                effectiveIntent.IsOpenRecommendation = false;
                effectiveIntent.IsOutOfScope = false;
                effectiveIntent.IsNoise = false;

                effectiveIntent.HasFreshConsultationSignal = false;
                effectiveIntent.HasExpandRecommendationSignal = false;
                effectiveIntent.HasNarrowRefinementSignal = false;
                effectiveIntent.IsOpenRecommendation = false;

                if (!string.IsNullOrWhiteSpace(parsedIntent.LookupField))
                    effectiveIntent.LookupField = parsedIntent.LookupField;

                if (!string.IsNullOrWhiteSpace(parsedIntent.FollowUpType))
                    effectiveIntent.FollowUpType = parsedIntent.FollowUpType;

                effectiveIntent.IsFollowUp = parsedIntent.IsFollowUp;
            }
            ApplySemanticPolicyUnderstanding(effectiveIntent, semanticResult);

            if (IsBudgetExpansionIntent(parsedIntent))
            {
                effectiveIntent = parsedIntent.Clone();

                effectiveIntent.IntentType = "refine";
                effectiveIntent.RouteFlow = ChatFlowType.Refinement;
                effectiveIntent.IsFollowUp = true;
                effectiveIntent.FollowUpType = "expand";
                effectiveIntent.HasExpandRecommendationSignal = true;
                effectiveIntent.HasNarrowRefinementSignal = true;

                effectiveIntent.IsDirectCompare = false;
                effectiveIntent.IsDirectProductLookup = false;
                effectiveIntent.LookupField = null;
                effectiveIntent.MentionedProducts.Clear();

                ClearCompareContextIfNeeded(existingProfile);
            }
            if (IsPolicyIntent(parsedIntent))
            {
                effectiveIntent = parsedIntent.Clone();
                effectiveIntent.IntentType = "rag_policy";
                effectiveIntent.RouteFlow = ChatFlowType.RagPolicy;
                effectiveIntent.IsFollowUp = false;
                effectiveIntent.FollowUpType = null;
                effectiveIntent.IsDirectCompare = false;
                effectiveIntent.IsOpenRecommendation = false;
                effectiveIntent.HasFreshConsultationSignal = false;
            }
            if (isFreshBrandOnlyRequestByText)
            {
                ResetOldRecommendationConstraintsForFreshBrandOnly(effectiveIntent);
            }
            bool isLookupIntent =
     effectiveIntent.IsDirectProductLookup ||
     string.Equals(effectiveIntent.IntentType, "product_lookup", StringComparison.OrdinalIgnoreCase) ||
     string.Equals(effectiveIntent.RouteFlow, ChatFlowType.ProductLookup, StringComparison.OrdinalIgnoreCase) ||
     string.Equals(effectiveIntent.FollowUpType, "lookup_followup", StringComparison.OrdinalIgnoreCase);

            if (!isLookupIntent && IsExplicitProductSearchRequest(normalizedMessage, effectiveIntent))
            {
                NormalizeExplicitProductSearchIntent(normalizedMessage, effectiveIntent, existingProfile);
                NormalizeExplicitProductSearchIntent(normalizedMessage, parsedIntent, existingProfile);
            }
            else
            {
                ApplyConversationActionRules(effectiveIntent, existingProfile);
            }
            PreserveDeterministicExclusions(parsedIntent, effectiveIntent);
            if (effectiveIntent.IsGreeting ||
    string.Equals(effectiveIntent.IntentType, "greeting", StringComparison.OrdinalIgnoreCase) ||
    string.Equals(effectiveIntent.RouteFlow, ChatFlowType.Greeting, StringComparison.OrdinalIgnoreCase))
            {
                effectiveIntent.IntentType = "greeting";
                effectiveIntent.RouteFlow = ChatFlowType.Greeting;
                effectiveIntent.IsFollowUp = false;
                effectiveIntent.FollowUpType = null;
                effectiveIntent.IsDirectProductLookup = false;
                effectiveIntent.IsProductSearch = false;
                effectiveIntent.IsOpenRecommendation = false;

                return new ChatOrchestrationContext
                {
                    Request = request,
                    ConversationId = conversationId,
                    OriginalMessage = originalMessage,
                    NormalizedMessage = normalizedMessage,
                    ExistingProfile = existingProfile,
                    State = state,
                    ParsedIntent = parsedIntent,
                    EffectiveIntent = effectiveIntent,
                    BaseRouting = new FlowRoutingResult
                    {
                        FlowType = ChatFlowType.Greeting,
                        Reason = "GreetingIntentGuard"
                    },
                    FinalRouting = new FlowRoutingResult
                    {
                        FlowType = ChatFlowType.Greeting,
                        Reason = "GreetingIntentGuard",
                        ShouldUseAiFallback = false,
                        ShouldUseDeterministicFlow = true
                    }
                };
            }
            _logger.LogWarning(
    "AFTER PRESERVE EXCLUSION => ParsedExcludedBrands={ParsedBrands}, ParsedExcludedProducts={ParsedProducts}, EffectiveIntentType={EffectiveIntentType}, EffectiveRouteFlow={EffectiveRouteFlow}, EffectiveFollowUpType={EffectiveFollowUpType}, EffectiveExcludedBrands={EffectiveBrands}, EffectiveExcludedProducts={EffectiveProducts}",
    string.Join(",", parsedIntent.ExcludedBrands),
    string.Join(",", parsedIntent.ExcludedProducts),
    effectiveIntent.IntentType,
    effectiveIntent.RouteFlow,
    effectiveIntent.FollowUpType,
    string.Join(",", effectiveIntent.ExcludedBrands),
    string.Join(",", effectiveIntent.ExcludedProducts)
);
            if (string.Equals(effectiveIntent.IntentType, "compare", StringComparison.OrdinalIgnoreCase)
                || effectiveIntent.IsDirectCompare)
            {
                effectiveIntent.PriceMin = null;
                effectiveIntent.PriceMax = null;
                effectiveIntent.TargetPrice = null;

                effectiveIntent.Brand = null;
                effectiveIntent.Category = null;
                effectiveIntent.Target = null;

                effectiveIntent.ForWork = false;
                effectiveIntent.ForSchool = false;
                effectiveIntent.ForCity = false;
                effectiveIntent.ForTour = false;

                effectiveIntent.WantsFuelSaving = false;
                effectiveIntent.WantsLargeStorage = false;
                effectiveIntent.WantsEasyControl = false;
                effectiveIntent.NeedsLowSeat = false;
            }
            if (effectiveIntent.IsBrandSwitch ||
    string.Equals(effectiveIntent.FollowUpType, "switch_brand", StringComparison.OrdinalIgnoreCase))
            {
                effectiveIntent.IntentType = "refine";
                effectiveIntent.IsFollowUp = true;
                effectiveIntent.IsDirectCompare = false;
                effectiveIntent.ComparisonFeature = null;

                ClearCompareContextIfNeeded(existingProfile);
            }
            if (
     !isRankingFromCurrentList &&
     MessageAsksForCheaperOption(normalizedMessage) &&
     !(
         existingProfile.HasActiveCompareContext &&
         existingProfile.LastComparedProducts != null &&
         existingProfile.LastComparedProducts.Count >= 2 &&
         LooksLikeCompareFollowUpInActiveCompareContext(normalizedMessage, effectiveIntent)
     )
 )
            {
                effectiveIntent.IntentType = "refine";
                effectiveIntent.IsFollowUp = true;
                effectiveIntent.HasNarrowRefinementSignal = true;
                effectiveIntent.ComparisonFeature = "price";
            }
            if (isFreshRecommendationByCurrentMessage)
            {
                effectiveIntent.PriceMin = parsedIntent.PriceMin;
                effectiveIntent.PriceMax = parsedIntent.PriceMax;
                effectiveIntent.TargetPrice = parsedIntent.TargetPrice;
                effectiveIntent.FilterType = parsedIntent.FilterType;

                effectiveIntent.Brand = parsedIntent.Brand;
                effectiveIntent.Category = parsedIntent.Category;
                effectiveIntent.Target = parsedIntent.Target;

                effectiveIntent.ForWork = parsedIntent.ForWork;
                effectiveIntent.ForSchool = parsedIntent.ForSchool;
                effectiveIntent.ForCity = parsedIntent.ForCity;
                effectiveIntent.ForTour = parsedIntent.ForTour;

                effectiveIntent.WantsFuelSaving = parsedIntent.WantsFuelSaving;
                effectiveIntent.WantsLargeStorage = parsedIntent.WantsLargeStorage;
                effectiveIntent.WantsEasyControl = parsedIntent.WantsEasyControl;
                effectiveIntent.NeedsLowSeat = parsedIntent.NeedsLowSeat;

                effectiveIntent.PrefersMaleStyle = parsedIntent.PrefersMaleStyle;
                effectiveIntent.PrefersFemaleStyle = parsedIntent.PrefersFemaleStyle;

                effectiveIntent.ComparisonFeature = parsedIntent.ComparisonFeature;
                effectiveIntent.RequestedStyles = parsedIntent.RequestedStyles;

                effectiveIntent.IsFollowUp = false;
                effectiveIntent.HasNarrowRefinementSignal = false;
                effectiveIntent.HasExpandRecommendationSignal = false;
                effectiveIntent.HasFreshConsultationSignal = true;
                if (isFreshBrandOnlyRequestByText)
                {
                    ResetOldRecommendationConstraintsForFreshBrandOnly(effectiveIntent);
                    effectiveIntent.Brand = parsedIntent.Brand;
                }
            }
            if (effectiveIntent.IsOutOfScope ||
    effectiveIntent.IsNoise ||
    effectiveIntent.IsAck ||
    effectiveIntent.IsGreeting)
            {
                return new ChatOrchestrationContext
                {
                    Request = request,
                    ConversationId = conversationId,
                    OriginalMessage = originalMessage,
                    NormalizedMessage = normalizedMessage,
                    ExistingProfile = existingProfile,
                    State = state,
                    ParsedIntent = parsedIntent,
                    EffectiveIntent = effectiveIntent,
                    BaseRouting = new FlowRoutingResult
                    {
                        FlowType = effectiveIntent.IsGreeting ? ChatFlowType.Greeting :
                                   effectiveIntent.IsOutOfScope ? ChatFlowType.OutOfScope :
                                   ChatFlowType.Unknown,
                        Reason = "EarlyIntentGuard"
                    },
                    FinalRouting = new FlowRoutingResult
                    {
                        FlowType = effectiveIntent.IsGreeting ? ChatFlowType.Greeting :
                                   effectiveIntent.IsOutOfScope ? ChatFlowType.OutOfScope :
                                   ChatFlowType.Unknown,
                        Reason = "EarlyIntentGuard",
                        ShouldUseAiFallback = false
                    }
                };
            }
            var contextDecision = MapTurnContextToRecommendationDecision(turnContext, effectiveIntent);

            var (mergedProfile, baseRouting, finalRouting) = await BuildRoutingAsync(
    conversationId,
    normalizedMessage,
    effectiveIntent,
    contextDecision,
    isFreshRecommendationByCurrentMessage);

            if (effectiveIntent != null &&
     MessageHasExplicitCategory(normalizedMessage) &&
     !MessageHasExplicitBrand(normalizedMessage) &&
     isFreshRecommendationByCurrentMessage &&
     !existingProfile.HasActiveRecommendationContext)
            {
                mergedProfile.PreferredBrand = null;
                effectiveIntent.Brand = null;
            }

            finalRouting = ApplyRoutingBiasFromTurnContext(
     finalRouting,
     turnContext,
     effectiveIntent,
     mergedProfile,
     normalizedMessage);
            if (IsPolicyIntent(effectiveIntent) || LooksLikeStrongPolicyQuestion(normalizedMessage))
            {
                finalRouting.FlowType = ChatFlowType.RagPolicy;
                finalRouting.ShouldUseDeterministicFlow = true;
                finalRouting.ShouldUseAiFallback = false;
                finalRouting.ShouldUseRag = true;
                finalRouting.Reason = "force_strong_policy_to_rag_after_routing";

                effectiveIntent.IntentType = "rag_policy";
                effectiveIntent.RouteFlow = ChatFlowType.RagPolicy;
                effectiveIntent.IsDirectProductLookup = false;
                effectiveIntent.IsProductSearch = false;
                effectiveIntent.IsOpenRecommendation = false;
                effectiveIntent.LookupField = null;
                effectiveIntent.LookupTargetType = null;
                effectiveIntent.MentionedProducts.Clear();
            }
            finalRouting = ForceExitCompareContextForRecommendationFollowUp(
    normalizedMessage,
    effectiveIntent,
    mergedProfile,
    finalRouting);
            if (
     !LooksLikeRelativeAlternativeRequest(normalizedMessage) &&
     mergedProfile.HasActiveCompareContext &&
     mergedProfile.LastComparedProducts != null &&
     mergedProfile.LastComparedProducts.Count >= 2 &&
     (
         string.Equals(effectiveIntent.IntentType, "compare", StringComparison.OrdinalIgnoreCase) ||
         effectiveIntent.IsDirectCompare ||
         string.Equals(effectiveIntent.RouteFlow, ChatFlowType.Compare, StringComparison.OrdinalIgnoreCase) ||
         string.Equals(effectiveIntent.FollowUpType, "compare_feature", StringComparison.OrdinalIgnoreCase)
     )
 )
            {
                effectiveIntent.IntentType = "compare";
                effectiveIntent.RouteFlow = ChatFlowType.Compare;
                effectiveIntent.IsDirectCompare = true;
                effectiveIntent.IsFollowUp = true;
                effectiveIntent.FollowUpType = "compare_feature";

                effectiveIntent.MentionedProducts = mergedProfile.LastComparedProducts
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Take(2)
                    .ToList();

                effectiveIntent.ComparisonFeature ??= DetectSimpleCompareFeature(normalizedMessage);

                finalRouting.FlowType = ChatFlowType.Compare;
                finalRouting.ShouldUseDeterministicFlow = true;
                finalRouting.ShouldUseAiFallback = false;
                finalRouting.Reason = "Forced by active compare feature follow-up";
            }
            // finalRouting = await ApplyContextualClassifierAsync(
            //     conversationId,
            //     normalizedMessage,
            //     effectiveIntent,
            //     mergedProfile,
            //     finalRouting);

            if (!IsTerminalCatalogIntent(parsedIntent) &&
                !LooksLikeOrderReferenceFollowUp(normalizedMessage) &&
                IsPolicyOrServiceIntent(effectiveIntent))
            {
                finalRouting.FlowType = ChatFlowType.RagPolicy;
                finalRouting.ShouldUseDeterministicFlow = true;
                finalRouting.ShouldUseAiFallback = false;
                finalRouting.ShouldUseRag = true;
                finalRouting.Reason = "semantic_policy_service_guard_to_rag";
            }

            var semanticQuery = BuildRagSemanticQuery(
                normalizedMessage,
                effectiveIntent,
                existingProfile,
                semanticResult);
            if (semanticResult != null)
            {
                await _conversationPreferenceService.SetSemanticContextAsync(conversationId, semanticResult);
            }
           
            LogContextSummary(
                conversationId,
                parsedIntent,
                effectiveIntent,
                turnContext,
                finalRouting,
                mergedProfile);

            return new ChatOrchestrationContext
            {
                Request = request,
                ConversationId = conversationId,
                OriginalMessage = originalMessage,
                NormalizedMessage = normalizedMessage,
                SemanticQuery = semanticQuery,
                ExistingProfile = mergedProfile,
                State = state,
                ParsedIntent = parsedIntent,
                EffectiveIntent = effectiveIntent,
                BaseRouting = baseRouting,
                FinalRouting = finalRouting
            };
        }
        private async Task<ChatResponse> ExecuteFlowAsync(ChatOrchestrationContext context)
        {
            var deterministicResult = await ExecuteDeterministicFlowAsync(context);
            if (deterministicResult != null)
                return deterministicResult;

            // Nếu compare flow trả về null mà không có reason cụ thể, KHÔNG fallback sang product search
            // Yêu cầu user nói rõ hơn thay vì tự động tìm sản phẩm mới
            if (string.Equals(context.FinalRouting?.FlowType, ChatFlowType.Compare, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(context.FinalRouting?.Reason, "Forced by recommendation list compare reference", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(context.FinalRouting?.Reason, "Forced by compare follow-up", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(context.FinalRouting?.Reason, "Forced by explicit compare intent", StringComparison.OrdinalIgnoreCase))
            {
                return new ChatResponse
                {
                    Success = true,
                    UsedAI = false,
                    ConversationId = context.ConversationId,
                    Reply = "Mình chua hieu ro ban muon so sanh nhung mau xe nao. Ban co the noi ro hon nhu \"so sanh Vision voi Latte\" hoac \"so sanh 2 xe dau tien\" nhe."
                };
            }

            if (string.Equals(context.FinalRouting?.Reason, "Ambiguous exclusion while compare context is active", StringComparison.OrdinalIgnoreCase))
            {
                var snapshot = BuildRecommendationSnapshot(context.ExistingProfile);

                _clarificationStateService.SetPending(
                    context.ConversationId,
                    $"AMBIGUOUS_COMPARE_EXCLUSION::{context.NormalizedMessage}::CTX::{snapshot}");
                return new ChatResponse
                {
                    Success = true,
                    UsedAI = false,
                    ConversationId = context.ConversationId,
                    Reply = "Ý bạn là muốn mình tư vấn lại và bỏ hãng/mẫu đó khỏi danh sách, hay bạn muốn tiếp tục so sánh hai mẫu vừa rồi? Bạn có thể trả lời: \"tư vấn lại\" hoặc \"so sánh tiếp\" nhé."
                };
            }

            if (string.Equals(context.FinalRouting?.Reason, "Compare missing second product", StringComparison.OrdinalIgnoreCase) ||
     string.Equals(context.FinalRouting?.Reason, "Explicit compare but only one product resolved", StringComparison.OrdinalIgnoreCase))
            {
                var firstProduct = context.EffectiveIntent?.MentionedProducts?
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .FirstOrDefault();

                if (!string.IsNullOrWhiteSpace(firstProduct))
                {
                    _clarificationStateService.SetPending(
                        context.ConversationId,
                        $"COMPARE_MISSING_PRODUCT::{firstProduct}");
                }

                var brand = context.EffectiveIntent?.Brand;

                var brandText = !string.IsNullOrWhiteSpace(brand)
                    ? brand
                    : "mẫu xe";

                var examples = string.Equals(brand, "Yamaha", StringComparison.OrdinalIgnoreCase)
                    ? "Yamaha Freego, Yamaha Grande, Yamaha Latte hoặc Yamaha Jupiter"
                    : "Vision, Latte, Freego hoặc Air Blade";
                var unknownCompareTarget = ExtractUnknownCompareTarget(context.NormalizedMessage, firstProduct);

                return new ChatResponse
                {
                    Success = true,
                    UsedAI = false,
                    ConversationId = context.ConversationId,
                    Reply = !string.IsNullOrWhiteSpace(firstProduct) && !string.IsNullOrWhiteSpace(unknownCompareTarget)
                        ? $"Mình tìm được **{firstProduct}**, nhưng chưa tìm thấy mẫu **{unknownCompareTarget}** trong dữ liệu shop nên chưa thể so sánh chính xác. Bạn nhập lại tên mẫu xe đó hoặc chọn một mẫu khác như: {examples}."
                        : !string.IsNullOrWhiteSpace(firstProduct)
                        ? $"Bạn đang muốn so sánh **{firstProduct}**. Bạn muốn so với mẫu {brandText} nào cụ thể? Ví dụ: {examples}."
                        : $"Bạn muốn so sánh với mẫu {brandText} nào cụ thể? Ví dụ: {examples}."
                };
            }
            if (string.Equals(context.FinalRouting?.Reason, "Ambiguous budget expansion while compare context is active", StringComparison.OrdinalIgnoreCase))
            {
                _clarificationStateService.SetPending(
                    context.ConversationId,
                    $"AMBIGUOUS_BUDGET_EXPAND_AFTER_COMPARE::{context.NormalizedMessage}");

                return new ChatResponse
                {
                    Success = true,
                    UsedAI = false,
                    ConversationId = context.ConversationId,
                    Reply =
    "Câu này đang hơi mơ hồ vì mình vừa so sánh hai xe cho bạn.\n\n" +
    "Bạn muốn **nới ngân sách để mình gợi ý thêm mẫu xe khác**, hay muốn **giữ hai mẫu vừa rồi và so sánh thêm tiêu chí khác**?\n\n" +
    "Bạn có thể trả lời: **tư vấn thêm** hoặc **giữ so sánh** nhé."
                };
            }
            _logger.LogWarning(
                "No flow returned a result. ConversationId={ConversationId}, FlowType={FlowType}, Message={Message}",
                context.ConversationId,
                context.FinalRouting?.FlowType ?? ChatFlowType.Unknown,
                context.NormalizedMessage);
            if (string.Equals(context.FinalRouting?.Reason, "Bare compare request with multiple recommendation candidates", StringComparison.OrdinalIgnoreCase))
            {
                return new ChatResponse
                {
                    Success = true,
                    UsedAI = false,
                    ConversationId = context.ConversationId,
                    Reply = "Mình đang có nhiều mẫu trong danh sách vừa gợi ý. Bạn muốn mình **so sánh 2 xe đầu**, **so sánh cả 3 mẫu**, hay chỉ định rõ 2 mẫu muốn so sánh?"
                };
            }
            var aiFallback = await TryAiFallbackAsync(context);
            if (aiFallback != null)
                return aiFallback;
            return new ChatResponse
            {
                Success = true,
                UsedAI = false,
                ConversationId = context.ConversationId,
                Reply = LooksLikeOtherBrandQuestionText(context.NormalizedMessage)
    ? "Bạn muốn mình tìm thêm lựa chọn khác theo tiêu chí nào vậy? Bạn có thể nói rõ tầm giá, hãng, loại xe hoặc nhu cầu sử dụng như đi học, đi làm, xe cho nữ nhé."
    : "Mình chưa xử lý trọn vẹn câu này theo ngữ cảnh hiện tại. Bạn thử nói rõ hơn một chút như tên xe đang quan tâm, hãng muốn lọc hoặc tiêu chí muốn ưu tiên nhé."
            };
        }
        private async Task<ChatResponse?> TryAiFallbackAsync(ChatOrchestrationContext context)
        {
            if (!context.FinalRouting.ShouldUseAiFallback)
                return null;

            if (LooksLikeUnsupportedDataQuestion(context.NormalizedMessage))
            {
                return new ChatResponse
                {
                    Success = true,
                    UsedAI = false,
                    ConversationId = context.ConversationId,
                    Reply = BuildUnsupportedScopeReply()
                };
            }

            try
            {
                var aiResponse = await _openAIService.AskAsync(new AIRequestContext
                {
                    ConversationId = context.ConversationId,
                    OriginalUserMessage = context.Request?.Message ?? context.NormalizedMessage,
                    EffectivePrompt = BuildFallbackPrompt(
                        context.NormalizedMessage,
                        context.ExistingProfile),
                    Channel = context.Request?.Channel ?? "web",
                    UserId = context.Request?.UserId
                });

                if (aiResponse != null && aiResponse.Success && !string.IsNullOrWhiteSpace(aiResponse.Reply))
                {
                    aiResponse.ConversationId ??= context.ConversationId;
                    aiResponse.UsedAI = true;
                    return aiResponse;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "AI fallback failed. ConversationId={ConversationId}, Message={Message}",
                    context.ConversationId,
                    context.NormalizedMessage);
            }

            return null;
        }
        private static string BuildUnsupportedScopeReply()
        {
            return "Phần này hiện mình chưa được huấn luyện/chưa có dữ liệu để trả lời chính xác. Bạn có thể hỏi về giá xe, tồn kho, tư vấn xe, so sánh xe, bảo hành, trả góp hoặc gặp nhân viên để được hỗ trợ.";
        }

        private static bool LooksLikeUnsupportedDataQuestion(string message)
        {
            var text = NormalizeText(message);

            if (string.IsNullOrWhiteSpace(text))
                return false;

            return text.Contains("tu lai") ||
                   text.Contains("xe tu hanh") ||
                   text.Contains("autopilot") ||
                   text.Contains("chong trom ai") ||
                   text.Contains("ai chong trom") ||
                   text.Contains("tri tue nhan tao") ||
                   text.Contains("chi nhanh o nhat") ||
                   text.Contains("chi nhanh tai nhat") ||
                   text.Contains("showroom o nhat") ||
                   text.Contains("showroom tai nhat") ||
                   text.Contains("bao hiem than vo") ||
                   text.Contains("bao hiem nhu o to") ||
                   text.Contains("bao hiem nhu oto");
        }
        private enum PolicyTopic
        {
            Unknown,
            Warranty,
            Installment,
            Delivery,
            Deposit,
            OutOfStock,
            Insurance,
            RegistrationFee,
            Rescue,
            BrakeSystem,
            FengShui,
            Payment,
            Promotion,
            TradeIn,
            Maintenance,
            TestRide
        }
        private static string? DetectPolicySlot(string message)
        {
            return DetectPolicyTopic(message) switch
            {
                PolicyTopic.Warranty => "warranty",
                PolicyTopic.Installment => "installment",
                PolicyTopic.Delivery => "delivery",
                PolicyTopic.Deposit => "deposit",
                PolicyTopic.OutOfStock => "out_of_stock",
                PolicyTopic.Insurance => "insurance",
                PolicyTopic.RegistrationFee => "registration_fee",
                PolicyTopic.Rescue => "rescue",
                PolicyTopic.BrakeSystem => "brake_system",
                PolicyTopic.FengShui => "fengshui",
                PolicyTopic.Payment => "payment",
                PolicyTopic.Promotion => "promotion",
                PolicyTopic.TradeIn => "trade_in",
                PolicyTopic.Maintenance => "maintenance",
                PolicyTopic.TestRide => "test_ride",
                _ => null
            };
        }
        private static PolicyTopic DetectPolicyTopic(string message)
        {
            var text = NormalizeText(message);

            bool asksStockOfSpecificProduct = LooksLikeDirectDbLookupQuestion(text);
            if (asksStockOfSpecificProduct)
                return PolicyTopic.Unknown;

            if (ContainsAny(text, "bao hanh", "bao hanh xe", "thoi han bao hanh", "bao hanh may", "bao hanh dong co"))
                return PolicyTopic.Warranty;

            if (ContainsAny(text, "tra gop", "mua gop", "gop xe", "lai suat", "tra truoc", "ho so tra gop") ||
    ((text.Contains("cmnd") || text.Contains("cccd")) && ContainsAny(text, "tra gop", "mua xe", "ho so", "giay to")))
                return PolicyTopic.Installment;

            if (ContainsAny(text, "giao xe", "giao hang", "giao tan nha", "ship xe", "ship tinh", "van chuyen", "nhan xe tai nha"))
                return PolicyTopic.Delivery;

            if (ContainsAny(text, "het hang", "het xe", "chua co hang", "dat truoc", "cho hang", "khi nao co hang", "bao lau co hang"))
                return PolicyTopic.OutOfStock;

            if (ContainsAny(text, "dat coc", "giu xe", "giu mau", "hoan coc", "coc xe", "tien coc"))
                return PolicyTopic.Deposit;

            if (ContainsAny(text, "bao hiem", "tnds", "bao hiem bat buoc", "mat cap", "tai nan"))
                return PolicyTopic.Insurance;

            if (ContainsAny(text, "bien so", "phi bien", "phi cap bien", "truoc ba", "lan banh", "bao giay", "dang ky xe"))
                return PolicyTopic.RegistrationFee;

            if (ContainsAny(text, "cuu ho", "chet may", "thung lop", "het xang", "mat chia khoa", "xe hong giua duong"))
                return PolicyTopic.Rescue;

            if (ContainsAny(text, "abs", "cbs", "phanh", "chong bo cung", "phanh ket hop"))
                return PolicyTopic.BrakeSystem;

            bool mentionsFengShui = ContainsAny(text, "menh", "phong thuy", "hop tuoi");
            bool mentionsColor = ContainsAny(text, "mau", "mau xe", "xe mau", "mau nao", "mau gi", "hop mau", "ky mau");
            if (mentionsFengShui && mentionsColor)
                return PolicyTopic.FengShui;

            if (ContainsAny(text, "thanh toan", "chuyen khoan", "quet the", "visa", "mastercard", "tien mat", "online"))
                return PolicyTopic.Payment;

            if (ContainsAny(text, "khuyen mai", "uu dai", "giam gia", "qua tang", "voucher"))
                return PolicyTopic.Promotion;

            if (ContainsAny(text, "thu cu", "doi moi", "len doi", "dinh gia xe cu", "doi xe cu"))
                return PolicyTopic.TradeIn;

            if (ContainsAny(text, "bao duong", "thay nhot", "bugi", "loc gio", "day curoa", "kiem tra dinh ky"))
                return PolicyTopic.Maintenance;

            if (ContainsAny(text, "lai thu", "test ride", "chay thu", "thu xe", "xem xe truc tiep", "showroom"))
                return PolicyTopic.TestRide;

            return PolicyTopic.Unknown;
        }
        private static bool LooksLikeDirectDbLookupQuestion(string message)
        {
            var text = NormalizeText(message);

            bool asksPriceOrStock =
                text.Contains("gia") ||
                text.Contains("bao nhieu") ||
                text.Contains("con hang") ||
                text.Contains("ton kho") ||
                text.Contains("co san") ||
                text.Contains("het hang");

            bool mentionsProduct =
                text.Contains("vision") ||
                text.Contains("air blade") ||
                text.Contains("grande") ||
                text.Contains("latte") ||
                text.Contains("freego") ||
                text.Contains("winner") ||
                text.Contains("exciter") ||
                text.Contains("sirius") ||
                text.Contains("wave") ||
                text.Contains("future") ||
                text.Contains("lead") ||
                text.Contains("sh");

            return asksPriceOrStock && mentionsProduct;
        }
        private static bool LooksLikeStrongPolicyQuestion(string message)
        {
            var text = NormalizeText(message);

            if (LooksLikeDirectDbLookupQuestion(text))
                return false;

            return DetectPolicyTopic(text) != PolicyTopic.Unknown;
        }
        private static string BuildPolicyQueryByTopic(PolicyTopic topic, string originalMessage)
        {
            return topic switch
            {
                PolicyTopic.Warranty
                    => "chính sách bảo hành xe máy bảo hành toàn quốc điều kiện bảo hành thời hạn bảo hành phụ tùng động cơ khung xe",

                PolicyTopic.Installment
                    => "chính sách mua xe trả góp hồ sơ trả góp lãi suất trả trước điều kiện trả góp duyệt hồ sơ",

                PolicyTopic.Delivery
                    => "dịch vụ giao hàng tận nơi giao xe tận nhà phí giao hàng thời gian giao hàng kiểm tra xe khi nhận",

                PolicyTopic.Deposit
                    => "quy trình đặt cọc giữ xe mức cọc hoàn cọc giữ màu giữ chương trình khuyến mãi",

                PolicyTopic.OutOfStock
                    => "xe hết hàng đặt trước giữ xe chờ hàng màu đặc biệt phiên bản giới hạn lịch giao xe",

                PolicyTopic.Insurance
                    => "bảo hiểm xe máy bảo hiểm TNDS bắt buộc bảo hiểm mất cắp bảo hiểm tai nạn",

                PolicyTopic.RegistrationFee
                    => "giá lăn bánh giá bao giấy phí biển số lệ phí trước bạ đăng ký xe biển số định danh",

                PolicyTopic.Rescue
     => "Dịch vụ cứu hộ xe máy 24/7 thủng lốp chết máy mất chìa khóa hết xăng phí dịch vụ",

                PolicyTopic.BrakeSystem
                    => "Phanh ABS và Phanh CBS khác gì nhau chống bó cứng phanh phanh kết hợp",

                PolicyTopic.FengShui
    => "màu xe theo phong thủy mệnh Kim Mộc Thủy Hỏa Thổ màu hợp màu kỵ",

                PolicyTopic.Payment
                    => "hình thức thanh toán tiền mặt chuyển khoản quẹt thẻ tín dụng phí giao dịch mua xe online",

                PolicyTopic.Promotion
                    => "chương trình khuyến mãi ưu đãi giảm giá quà tặng sinh viên phụ kiện",

                PolicyTopic.TradeIn
                    => "chương trình thu cũ đổi mới định giá xe cũ trợ giá lên đời thanh toán chênh lệch",

                PolicyTopic.Maintenance
                    => "dịch vụ bảo dưỡng định kỳ gói bảo dưỡng thay nhớt bugi dây curoa lịch bảo dưỡng",

                PolicyTopic.TestRide
                    => "đăng ký lái thử xe điều kiện lái thử bằng lái A1 A2 CMND CCCD quy trình lái thử",

                _ => originalMessage
            };
        }
        private static string BuildFastPolicyQuery(string message)
        {
            var text = NormalizeText(message);

            if (text.Contains("bao hanh"))
                return "chính sách bảo hành xe máy Honda Yamaha Suzuki SYM Piaggio thời hạn bảo hành";

            if (text.Contains("tra gop"))
                return "chính sách mua xe trả góp hồ sơ trả góp điều kiện trả góp quy trình trả góp";

            if (text.Contains("giay to") || text.Contains("giay tu") || text.Contains("thu tuc") || text.Contains("mua xe"))
                return "giấy tờ cần chuẩn bị khi mua xe máy CMND CCCD đăng ký xe hồ sơ trả góp";

            if (text.Contains("bao duong"))
                return "lịch bảo dưỡng xe máy mốc bảo dưỡng định kỳ";
            if (text.Contains("hoan tien") || text.Contains("doi xe") || text.Contains("doi tra"))
                return "chính sách đổi trả hoàn tiền đổi xe 7 ngày xe chưa đăng ký đã xuất hóa đơn bấm biển thu cũ đổi mới";

            if (text.Contains("lai thu") || text.Contains("thu xe") || text.Contains("test ride") || text.Contains("chay thu"))
                return "chính sách lái thử xe máy showroom giấy tờ cần mang CMND CCCD giấy phép lái xe";
            return message;
        }
        private static string BuildExpandedRagPolicyQuery(
     string? originalMessage,
     string? normalizedMessage,
     string? semanticQuery)
        {
            var raw = $"{originalMessage} {normalizedMessage} {semanticQuery}".Trim();

            var topic = DetectPolicyTopic(raw);
            var topicQuery = BuildPolicyQueryByTopic(topic, raw);

            var parts = new List<string>
{
    topic == PolicyTopic.Unknown ? raw : topicQuery
};

            return string.Join(" ", parts)
                .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Aggregate(new List<string>(), (acc, term) =>
                {
                    if (!acc.Contains(term, StringComparer.OrdinalIgnoreCase))
                        acc.Add(term);
                    return acc;
                })
                .DefaultIfEmpty(raw)
                .Aggregate((left, right) => $"{left} {right}");
        }
        private static bool LooksLikeStockPolicyQuestion(string normalizedText)
        {
            var text = NormalizeText(normalizedText);

            bool hasStockWord =
                text.Contains("het xe") ||
                text.Contains("het hang") ||
                text.Contains("chua co hang") ||
                text.Contains("cho hang") ||
                text.Contains("dat truoc") ||
                text.Contains("giu xe") ||
                text.Contains("bao lau co hang") ||
                text.Contains("khi nao co hang");

            bool asksPolicy =
                text.Contains("thi sao") ||
                text.Contains("lam sao") ||
                text.Contains("xu ly") ||
                text.Contains("co dat duoc") ||
                text.Contains("dat truoc duoc") ||
                text.Contains("cho duoc") ||
                text.Contains("bao lau") ||
                text.Contains("khi nao");

            bool mentionsSpecificProduct =
                text.Contains("vision") ||
                text.Contains("air blade") ||
                text.Contains("grande") ||
                text.Contains("latte") ||
                text.Contains("freego") ||
                text.Contains("winner") ||
                text.Contains("exciter") ||
                text.Contains("sirius") ||
                text.Contains("wave") ||
                text.Contains("future") ||
                text.Contains("sh ");

            bool directStockLookup =
                mentionsSpecificProduct &&
                (
                    text.Contains("con hang") ||
                    text.Contains("co san") ||
                    text.Contains("het hang") ||
                    text.Contains("ton kho")
                ) &&
                !asksPolicy;

            return hasStockWord && asksPolicy && !directStockLookup;
        }
        private async Task<ChatResponse> HandleRagPolicyAsync(ChatOrchestrationContext context)
        {
            var ragContext = await TryGetRagContextAsync(context);

            if (string.IsNullOrWhiteSpace(ragContext))
            {
                return new ChatResponse
                {
                    Success = true,
                    UsedAI = false,
                    ConversationId = context.ConversationId,
                    Reply = "Phần này hiện mình chưa có dữ liệu để trả lời chính xác. Bạn có thể bấm **Gặp nhân viên** để được hỗ trợ chính xác hơn nhé."
                };
            }
            return new ChatResponse
            {
                Success = true,
                UsedAI = false,
                UsedTool = "RAG",
                ConversationId = context.ConversationId,
                Reply = BuildFastPolicyReply(
    $"{context.OriginalMessage} {context.NormalizedMessage}",
    ragContext,
    DetectPolicyTopic($"{context.OriginalMessage} {context.NormalizedMessage}"))
            };
        }
        private static string BuildFastPolicyReply(string message, string ragContext, PolicyTopic topic)
        {
            var text = NormalizeText(message);
            var values = ExtractRagValueLines(ragContext)
     .Select(CleanPolicyValue)
     .Where(IsUsefulPolicyLine)
     .Where(x => !NormalizeText(x).StartsWith("mo ta:"))
     .Where(x => !NormalizeText(x).StartsWith("thuong hieu:"))
     .Where(x => !NormalizeText(x).StartsWith("gia:"))
     .Where(x => !NormalizeText(x).StartsWith("tinh trang:"))
     .Distinct(StringComparer.OrdinalIgnoreCase)
     .Take(5)
     .ToList();
            if (topic == PolicyTopic.Delivery)
            {
                return "Shop có hỗ trợ **giao xe tận nhà** nhé.\n" +
                       "- Nội thành thường được miễn phí và giao trong khoảng 1-2 giờ.\n" +
                       "- Ngoại thành hoặc tỉnh xa có thể tính phí tùy khoảng cách.\n" +
                       "- Khi nhận xe, bạn được kiểm tra ngoại quan và nổ máy trước khi ký nhận.\n\n" +
                       "Nếu bạn muốn biết phí giao cụ thể, bạn cho mình khu vực nhận xe để nhân viên kiểm tra chính xác hơn nhé.";
            }

            if (topic == PolicyTopic.OutOfStock)
            {
                return "Nếu mẫu xe hoặc màu xe đang hết hàng, shop có thể hỗ trợ **đặt trước/giữ xe**.\n" +
                       "- Thường có thể đặt cọc để giữ xe, giữ màu hoặc giữ ưu đãi.\n" +
                       "- Thời gian có hàng phụ thuộc mẫu xe, màu xe và lịch nhập kho.\n" +
                       "- Với màu đặc biệt hoặc phiên bản giới hạn, nhân viên cần kiểm tra trực tiếp với kho.\n\n" +
                       "Bạn có thể để lại số điện thoại hoặc bấm **Gặp nhân viên** để được báo lịch hàng chính xác.";
            }

            if (topic == PolicyTopic.Rescue)
            {
                return "Shop có hỗ trợ thông tin **cứu hộ xe máy** trong các trường hợp như thủng lốp, chết máy, hết xăng hoặc mất chìa khóa.\n" +
                       "- Nếu lỗi kỹ thuật trong thời gian bảo hành và thuộc phạm vi hỗ trợ, có thể được hỗ trợ miễn phí theo điều kiện.\n" +
                       "- Các trường hợp ngoài phạm vi có thể phát sinh phí di chuyển.\n\n" +
                       "Bạn nên bấm **Gặp nhân viên** để được báo phí và khu vực hỗ trợ chính xác trước khi kỹ thuật viên xuất phát.";
            }

            if (topic == PolicyTopic.BrakeSystem)
            {
                return "ABS và CBS là 2 hệ thống phanh khác nhau:\n" +
                       "- **ABS**: chống bó cứng phanh, giúp bánh xe không bị khóa cứng khi phanh gấp, an toàn hơn trên đường trơn.\n" +
                       "- **CBS**: phanh kết hợp, khi bóp một bên phanh thì lực phanh được phân bổ giữa bánh trước và bánh sau.\n\n" +
                       "Nếu ưu tiên an toàn khi phanh gấp, ABS thường đáng chọn hơn. Nếu đi hằng ngày và muốn tiết kiệm chi phí, CBS vẫn ổn.";
            }

            if (topic == PolicyTopic.FengShui)
            {
                return BuildFengShuiReply(text);
            }
            if (topic == PolicyTopic.Payment)
            {
                return "Shop hỗ trợ nhiều hình thức thanh toán:\n" +
                       "- Tiền mặt tại cửa hàng\n" +
                       "- Chuyển khoản ngân hàng\n" +
                       "- Quẹt thẻ tùy điều kiện cửa hàng\n\n" +
                       "Với thanh toán online hoặc quẹt thẻ, bạn nên bấm **Gặp nhân viên** để kiểm tra phí giao dịch và xác nhận thông tin thanh toán chính xác.";
            }

            if (topic == PolicyTopic.Promotion)
            {
                return "Shop có thể có các chương trình **khuyến mãi/ưu đãi** theo từng thời điểm.\n" +
                       "- Ưu đãi có thể là giảm giá, tặng phụ kiện hoặc hỗ trợ phí dịch vụ.\n" +
                       "- Chương trình có thể thay đổi theo mẫu xe, màu xe và thời gian mua.\n\n" +
                       "Bạn có thể bấm **Gặp nhân viên** để kiểm tra khuyến mãi hiện tại chính xác nhất.";
            }

            if (topic == PolicyTopic.TradeIn)
            {
                return "Shop có hỗ trợ chương trình **thu cũ đổi mới** tùy tình trạng xe.\n" +
                       "- Nhân viên/kỹ thuật viên sẽ kiểm tra xe cũ, giấy tờ và tình trạng thực tế.\n" +
                       "- Sau khi định giá, bạn có thể bù phần chênh lệch để đổi sang xe mới.\n\n" +
                       "Bạn nên bấm **Gặp nhân viên** để được định giá xe cũ chính xác hơn.";
            }

            if (topic == PolicyTopic.Maintenance)
            {
                return "Shop có hỗ trợ thông tin **bảo dưỡng xe máy**.\n" +
                       "- Nên bảo dưỡng định kỳ theo số km hoặc thời gian sử dụng.\n" +
                       "- Các hạng mục thường gặp gồm thay nhớt, kiểm tra phanh, bugi, lọc gió, dây curoa tùy dòng xe.\n\n" +
                       "Nếu bạn cho biết mẫu xe và số km đã đi, nhân viên có thể tư vấn mốc bảo dưỡng phù hợp hơn.";
            }

            if (topic == PolicyTopic.TestRide)
            {
                return "Shop có thể hỗ trợ **lái thử xe** tùy mẫu xe và lịch showroom.\n" +
                       "- Bạn nên mang CMND/CCCD và giấy phép lái xe phù hợp.\n" +
                       "- Nhân viên sẽ hướng dẫn khu vực lái thử và kiểm tra mẫu xe còn sẵn.\n\n" +
                       "Bạn có thể bấm **Gặp nhân viên** để đặt lịch lái thử trước.";
            }

            if (topic == PolicyTopic.RegistrationFee)
            {
                return "Giá lăn bánh thường gồm:\n" +
                       "- Giá niêm yết của xe\n" +
                       "- Lệ phí trước bạ\n" +
                       "- Phí cấp biển số\n" +
                       "- Bảo hiểm TNDS bắt buộc\n\n" +
                       "Phí biển số có thể khác nhau theo khu vực đăng ký, nên nếu muốn tính chính xác, bạn cho mình tỉnh/thành phố đăng ký xe nhé.";
            }

            if (topic == PolicyTopic.Insurance)
            {
                return "Shop có thông tin về **bảo hiểm xe máy**:\n" +
                       "- Bảo hiểm TNDS bắt buộc\n" +
                       "- Một số gói bảo hiểm tai nạn hoặc mất cắp tùy chương trình\n\n" +
                       "Chi tiết quyền lợi và phí có thể thay đổi theo gói, bạn nên bấm **Gặp nhân viên** để được kiểm tra chính xác.";
            }
            if (text.Contains("bao hanh"))
            {
                var warrantyLines = values
    .Where(x =>
    {
        var line = NormalizeText(x);

        bool isWarranty = line.Contains("bao hanh");
        bool isBrandPolicy =
            line.StartsWith("honda:") ||
            line.StartsWith("yamaha:") ||
            line.StartsWith("suzuki:") ||
            line.StartsWith("piaggio:") ||
            line.StartsWith("sym:");

        bool isBadOperationalLine =
            line.Contains("xu ly") ||
            line.Contains("dai ly") ||
            line.Contains("head") ||
            line.Contains("town") ||
            line.Contains("phu kien") ||
            line.Contains("qua tang");

        return isWarranty && isBrandPolicy && !isBadOperationalLine;
    })
    .Take(5)
    .ToList();

                if (warrantyLines.Count > 0)
                {
                    return "Chính sách bảo hành hiện có trong dữ liệu shop:\n" +
                           string.Join("\n", warrantyLines.Select(x => $"- {x}")) +
                           "\n\nNếu bạn cần kiểm tra theo mẫu xe hoặc tình trạng xe cụ thể, bạn có thể bấm **Gặp nhân viên** nhé.";
                }
            }
            if (text.Contains("hoan tien") || text.Contains("doi xe") || text.Contains("doi tra"))
            {
                var returnLines = values
                    .Where(x =>
                    {
                        var line = NormalizeText(x);

                        bool relevant =
                            line.Contains("doi tra") ||
                            line.Contains("doi xe") ||
                            line.Contains("hoan tien") ||
                            line.Contains("hoan coc") ||
                            line.Contains("7 ngay") ||
                            line.Contains("chua dang ky") ||
                            line.Contains("da xuat hoa don") ||
                            line.Contains("bấm biển") ||
                            line.Contains("bam bien") ||
                            line.Contains("thu cu doi moi") ||
                            line.Contains("khau hao");

                        bool noise =
                            line.Contains("tra gop") ||
                            line.Contains("lai suat") ||
                            line.Contains("muc tra hang thang") ||
                            line.Contains("nhan xe va thanh toan") ||
                            line.Contains("cmnd") ||
                            line.Contains("cccd") ||
                            line.Contains("lich su tin dung");

                        return relevant && !noise;
                    })
                    .Where(x => !NormalizeText(x).EndsWith(":"))
                    .Take(4)
                    .ToList();

                if (returnLines.Count == 0)
                {
                    return "Về đổi xe/hoàn tiền, shop cần kiểm tra tình trạng xe, hóa đơn, đăng ký/bấm biển và lý do đổi trả. Bạn có thể bấm **Gặp nhân viên** để được kiểm tra chính xác theo trường hợp cụ thể nhé.";
                }

                return "Về đổi xe/hoàn tiền, thông tin hiện có của shop là:\n" +
                       string.Join("\n", returnLines.Select(x => $"- {x}")) +
                       "\n\nChính sách thực tế còn phụ thuộc tình trạng xe và hồ sơ mua xe, bạn có thể bấm **Gặp nhân viên** để được kiểm tra kỹ hơn nhé.";
            }
            if (text.Contains("lai thu") || text.Contains("thu xe") || text.Contains("test ride") || text.Contains("chay thu"))
            {
                var testRideLines = values
                    .Where(x =>
                    {
                        var line = NormalizeText(x);

                        bool relevant =
                            line.Contains("lai thu") ||
                            line.Contains("thu xe") ||
                            line.Contains("test ride") ||
                            line.Contains("showroom") ||
                            line.Contains("cmnd") ||
                            line.Contains("cccd") ||
                            line.Contains("bang lai") ||
                            line.Contains("giay phep lai xe") ||
                            line.Contains("nhan vien huong dan");

                        bool noise =
                            line.Contains("doi tra") ||
                            line.Contains("hoan tien") ||
                            line.Contains("tra gop") ||
                            line.Contains("lai suat") ||
                            line.Contains("muc tra hang thang") ||
                            line.Contains("ktv kiem tra");

                        return relevant && !noise;
                    })
                    .Where(x => !NormalizeText(x).EndsWith(":"))
                    .Take(4)
                    .ToList();

                if (testRideLines.Count == 0 || testRideLines.All(x => NormalizeText(x).Contains("cmnd") || NormalizeText(x).Contains("cccd")))
                {
                    return "Để lái thử, bạn nên mang theo **CMND/CCCD** và **giấy phép lái xe phù hợp**. Khi tới showroom, nhân viên sẽ kiểm tra mẫu xe còn sẵn, hướng dẫn khu vực lái thử và hỗ trợ bạn an toàn nhé.";
                }

                return "Về lái thử xe, thông tin hiện có của shop là:\n" +
                       string.Join("\n", testRideLines.Select(x => $"- {x}")) +
                       "\n\nBạn có thể bấm **Gặp nhân viên** để kiểm tra mẫu xe và lịch hỗ trợ lái thử tại showroom nhé.";
            }
            if (text.Contains("tra gop") || text.Contains("gop") ||
       ((text.Contains("cmnd") || text.Contains("cccd")) && text.Contains("tra")))
            {
                if (text.Contains("cmnd") || text.Contains("cccd"))
                {
                    var cmndLines = values
                        .Where(x =>
                        {
                            var line = NormalizeText(x);
                            return line.Contains("cmnd") || line.Contains("cccd");
                        })
                        .Where(x => !NormalizeText(x).EndsWith(":"))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Take(3)
                        .ToList();

                    if (cmndLines.Count == 0)
                    {
                        cmndLines = new List<string>
        {
            "CMND/CCCD còn hạn.",
            "Có thể cần bản photo công chứng tùy đơn vị tài chính."
        };
                    }

                    return "Có, khi mua xe trả góp bạn thường cần chuẩn bị **CMND/CCCD**.\n" +
                           string.Join("\n", cmndLines.Select(x => $"- {x}")) +
                           "\n\nNgoài ra, hồ sơ có thể cần thêm thông tin cá nhân, hợp đồng tín dụng hoặc kiểm tra lịch sử tín dụng tùy đơn vị tài chính nhé.";
                }
                var installmentLines = values
                    .Where(x =>
                    {
                        var line = NormalizeText(x);
                        return line.Contains("cmnd") ||
                               line.Contains("cccd") ||
                               line.Contains("thu nhap") ||
                               line.Contains("lich su tin dung") ||
                               line.Contains("hop dong") ||
                               line.Contains("tra truoc") ||
                               line.Contains("lai suat") ||
                               line.Contains("ho so");
                    })
                    .Where(x => !NormalizeText(x).EndsWith(":"))
                    .Take(5)
                    .ToList();

                if (installmentLines.Count == 0)
                {
                    installmentLines = new List<string>
        {
            "CMND/CCCD còn hạn.",
            "Thông tin cá nhân và hồ sơ theo yêu cầu của đơn vị tài chính.",
            "Có thể cần chứng minh thu nhập hoặc lịch sử tín dụng tùy trường hợp."
        };
                }

                return "Về mua xe trả góp, bạn thường cần chuẩn bị:\n" +
                       string.Join("\n", installmentLines.Select(x => $"- {x}")) +
                       "\n\nHồ sơ thực tế có thể thay đổi theo đơn vị tài chính, bạn có thể bấm **Gặp nhân viên** để được kiểm tra kỹ hơn nhé.";
            }

            if (text.Contains("giay to") || text.Contains("giay tu") || text.Contains("mua xe") || text.Contains("thu tuc"))
            {
                var documentLines = values
                    .Where(x =>
                    {
                        var line = NormalizeText(x);
                        return line.Contains("cmnd") ||
                               line.Contains("cccd") ||
                               line.Contains("dang ky") ||
                               line.Contains("bien so") ||
                               line.Contains("ca vet") ||
                               line.Contains("ho so");
                    })
                    .Where(x =>
                    {
                        var line = NormalizeText(x);
                        return !line.Contains("kiem tra ho so") &&
                               !line.Contains("tham dinh") &&
                               !line.Contains("hop dong tin dung") &&
                               !line.Contains("muc tra hang thang");
                    })
                    .Take(5)
                    .ToList();

                if (documentLines.Count > 0)
                {
                    return "Khi mua xe, bạn nên chuẩn bị:\n" +
                           string.Join("\n", documentLines.Select(x => $"- {x}")) +
                           "\n\nNếu bạn mua trả góp hoặc cần hỗ trợ đăng ký biển số, nhân viên có thể kiểm tra hồ sơ cụ thể giúp bạn.";
                }

                return "Khi mua xe, bạn cần chuẩn bị **CMND/CCCD còn hạn**. Nếu mua trả góp, có thể cần thêm hồ sơ theo yêu cầu của đơn vị tài chính. Bạn có thể bấm **Gặp nhân viên** để được hướng dẫn chi tiết hơn nhé.";
            }

            return BuildSimplePolicyReplyFromRag(ragContext);
        }
        private static string BuildFengShuiReply(string normalizedMessage)
        {
            var text = NormalizeText(normalizedMessage);

            if (text.Contains("kim"))
            {
                return "Người **mệnh Kim** thường hợp các màu:\n" +
                       "- Trắng\n- Bạc\n- Ghi\n- Vàng, nâu đất\n\n" +
                       "Nên hạn chế màu đỏ, hồng, cam. Nếu cần, mình có thể lọc tiếp mẫu xe theo màu và ngân sách.";
            }

            if (text.Contains("moc"))
            {
                return "Người **mệnh Mộc** thường hợp các màu:\n" +
                       "- Xanh lá\n- Đen\n- Xanh dương\n\n" +
                       "Nên hạn chế màu trắng, bạc, ghi. Nếu cần, mình có thể lọc tiếp mẫu xe theo màu và ngân sách.";
            }

            if (text.Contains("thuy"))
            {
                return "Người **mệnh Thủy** thường hợp các màu:\n" +
                       "- Đen\n- Xanh dương\n- Trắng, bạc, ghi\n\n" +
                       "Nên hạn chế màu vàng và nâu đất. Nếu cần, mình có thể lọc tiếp mẫu xe theo màu và ngân sách.";
            }

            if (text.Contains("hoa"))
            {
                return "Người **mệnh Hỏa** thường hợp các màu:\n" +
                       "- Đỏ\n- Hồng\n- Cam\n- Xanh lá\n\n" +
                       "Nên hạn chế màu đen và xanh dương. Nếu cần, mình có thể lọc tiếp mẫu xe theo màu và ngân sách.";
            }

            if (text.Contains("tho"))
            {
                return "Người **mệnh Thổ** thường hợp các màu:\n" +
                       "- Vàng\n- Nâu đất\n- Đỏ, hồng, cam\n\n" +
                       "Nên hạn chế màu xanh lá. Nếu cần, mình có thể lọc tiếp mẫu xe theo màu và ngân sách.";
            }

            return "Bạn đang quan tâm màu xe theo phong thủy. Bạn cho mình biết bạn thuộc mệnh **Kim, Mộc, Thủy, Hỏa hay Thổ**, mình sẽ gợi ý màu hợp hơn nhé.";
        }
        private static string CleanPolicyValue(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return string.Empty;

            var text = value.Trim();
            text = Regex.Replace(text, @"\bStructured RAG facts.*$", "", RegexOptions.IgnoreCase).Trim();

            text = Regex.Replace(text, @"\bsource\s*:\s*.*$", "", RegexOptions.IgnoreCase).Trim();
            text = Regex.Replace(text, @"\bdomain\s*:\s*\S+", "", RegexOptions.IgnoreCase).Trim();
            text = Regex.Replace(text, @"\bslot\s*:\s*\S+", "", RegexOptions.IgnoreCase).Trim();
            text = Regex.Replace(text, @"\bbrand\s*:\s*\S*", "", RegexOptions.IgnoreCase).Trim();

            text = Regex.Replace(text, @"^\s*value\s*:\s*", "", RegexOptions.IgnoreCase).Trim();
            text = Regex.Replace(text, @"^[""“”']+", "");
            text = Regex.Replace(text, @"[""“”']+$", "");
            text = Regex.Replace(text, @"^[-–•\s]+", "");

            text = Regex.Replace(text, @"^(Xử lý|Xu ly)\s*:\s*", "", RegexOptions.IgnoreCase);
            text = Regex.Replace(text, @"^(Quy trình mua trả góp|Quy trinh mua tra gop)\s*:\s*", "", RegexOptions.IgnoreCase);
            text = Regex.Replace(text, @"^(Điều kiện mua trả góp|Dieu kien mua tra gop)\s*:\s*", "", RegexOptions.IgnoreCase);
            text = Regex.Replace(text, @"^(Hồ sơ cần chuẩn bị|Ho so can chuan bi)\s*:\s*", "", RegexOptions.IgnoreCase);
            text = Regex.Replace(text, @"^(Giấy tờ|Giay to)\s*:\s*", "", RegexOptions.IgnoreCase);

            return text.Trim();
        }
        private static bool IsUsefulPolicyLine(string line)
        {
            if (string.IsNullOrWhiteSpace(line))
                return false;

            var text = line.Trim();

            if (text.Length < 8)
                return false;

            if (text.EndsWith(":"))
                return false;

            var normalized = NormalizeText(text);

            if (normalized == "ho so can chuan bi" ||
                normalized == "quy trinh mua tra gop" ||
                normalized == "dieu kien mua tra gop" ||
                normalized == "giay to" ||
                normalized == "xu ly")
            {
                return false;
            }

            if (normalized.StartsWith("domain:") ||
                normalized.StartsWith("slot:") ||
                normalized.StartsWith("brand:") ||
                normalized.StartsWith("source:") ||
                normalized == "---")
            {
                return false;
            }

            return true;
        }
        private static string BuildSimplePolicyReplyFromRag(string ragContext)
        {
            var values = ExtractRagValueLines(ragContext)
     .Select(CleanPolicyValue)
     .Where(IsUsefulPolicyLine)
     .Where(x => !NormalizeText(x).StartsWith("mo ta:"))
     .Where(x => !NormalizeText(x).StartsWith("thuong hieu:"))
     .Where(x => !NormalizeText(x).StartsWith("gia:"))
     .Where(x => !NormalizeText(x).StartsWith("tinh trang:"))
     .Where(x => !NormalizeText(x).Contains("la mau xe"))
     .Distinct(StringComparer.OrdinalIgnoreCase)
     .Take(5)
     .ToList();

            if (values.Count == 0)
            {
                return "Mình chưa tìm thấy thông tin chính sách phù hợp trong dữ liệu hiện tại. Bạn có thể bấm **Gặp nhân viên** để được hỗ trợ chính xác hơn nhé.";
            }

            return "Theo thông tin hiện có của shop:\n" +
                   string.Join("\n", values.Select(x => $"- {x}")) +
                   "\n\nNếu bạn cần kiểm tra chi tiết theo trường hợp cụ thể, bạn có thể bấm **Gặp nhân viên** nhé.";
        }
        private static List<string> ExtractRagValueLines(string ragContext)
        {
            var result = new List<string>();

            if (string.IsNullOrWhiteSpace(ragContext))
                return result;

            var lines = ragContext
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList();

            foreach (var line in lines)
            {
                var text = line.Trim();

                if (string.IsNullOrWhiteSpace(text))
                    continue;

                var valueMatches = Regex.Matches(
                    text,
                    @"\bvalue\s*:\s*(.*?)(?=\s+\b(source|domain|slot|brand)\s*:|$)",
                    RegexOptions.IgnoreCase);

                foreach (Match match in valueMatches)
                {
                    var value = match.Groups[1].Value.Trim();

                    if (!string.IsNullOrWhiteSpace(value))
                        result.Add(value);
                }
            }

            if (result.Count > 0)
                return result;

            foreach (var line in lines)
            {
                var text = Regex.Replace(
                    line.Trim(),
                    @"\b(domain|slot|brand|source|value)\s*:\s*",
                    "",
                    RegexOptions.IgnoreCase).Trim();

                if (string.IsNullOrWhiteSpace(text) || text == "---")
                    continue;

                result.Add(text);
            }

            return result;
        }
        private async Task<ChatResponse?> ExecuteDeterministicFlowAsync(ChatOrchestrationContext context)
        {
            _logger.LogWarning(
                "FINAL ROUTING => ConversationId={ConversationId}, FlowType={FlowType}, Reason={Reason}, Message={Message}",
                context.ConversationId,
                context.FinalRouting?.FlowType,
                context.FinalRouting?.Reason,
                context.NormalizedMessage);

            var flowType = context.FinalRouting?.FlowType ?? ChatFlowType.Unknown;

            Console.WriteLine("=== TELEGRAM/CHAT FLOW DEBUG ===");
            Console.WriteLine($"Channel: {context.Request?.Channel}");
            Console.WriteLine($"UserId: {context.Request?.UserId}");
            Console.WriteLine($"ConversationId: {context.ConversationId}");
            Console.WriteLine($"Message: {context.NormalizedMessage}");
            Console.WriteLine($"FlowType: {flowType}");
            Console.WriteLine($"Reason: {context.FinalRouting?.Reason}");
            Console.WriteLine($"IntentType: {context.EffectiveIntent?.IntentType}");
            Console.WriteLine($"IsOpenRecommendation: {context.EffectiveIntent?.IsOpenRecommendation}");
            Console.WriteLine($"HasFreshConsultationSignal: {context.EffectiveIntent?.HasFreshConsultationSignal}");
            Console.WriteLine($"Brand: {context.EffectiveIntent?.Brand}");
            Console.WriteLine($"Category: {context.EffectiveIntent?.Category}");
            Console.WriteLine($"PriceMin: {context.EffectiveIntent?.PriceMin}");
            Console.WriteLine($"PriceMax: {context.EffectiveIntent?.PriceMax}");
            Console.WriteLine($"TargetPrice: {context.EffectiveIntent?.TargetPrice}");

            if (string.Equals(flowType, ChatFlowType.Greeting, StringComparison.OrdinalIgnoreCase))
            {
                return new ChatResponse
                {
                    Success = true,
                    UsedAI = false,
                    ConversationId = context.ConversationId,
                    Reply = "Xin chào 👋 Mình có thể hỗ trợ bạn tra cứu giá xe, kiểm tra tồn kho, tư vấn xe phù hợp hoặc tra cứu đơn hàng."
                };
            }

            if (string.Equals(flowType, ChatFlowType.RagPolicy, StringComparison.OrdinalIgnoreCase))
            {
                return await HandleRagPolicyAsync(context);
            }

            if (!string.Equals(flowType, ChatFlowType.OrderLookup, StringComparison.OrdinalIgnoreCase) &&
                HumanSupportHelper.LooksLikeHumanSupportOrAfterSalesRequest(context.NormalizedMessage) &&
                !LooksLikeInformationalPolicyQuestion(context.NormalizedMessage))
            {
                return new ChatResponse
                {
                    Success = true,
                    UsedAI = false,
                    ConversationId = context.ConversationId,
                    Reply = HumanSupportHelper.BuildReply(context.NormalizedMessage, context.Request.Channel)
                };
            }

            if (string.Equals(flowType, ChatFlowType.OutOfScope, StringComparison.OrdinalIgnoreCase))
            {
                return new ChatResponse
                {
                    Success = true,
                    UsedAI = false,
                    ConversationId = context.ConversationId,
                    Reply = BuildUnsupportedScopeReply()
                };
            }

            if (LooksLikeUnsupportedDataQuestion(context.NormalizedMessage))
            {
                return new ChatResponse
                {
                    Success = true,
                    UsedAI = false,
                    ConversationId = context.ConversationId,
                    Reply = BuildUnsupportedScopeReply()
                };
            }

            if (context.EffectiveIntent?.IsNoise == true)
            {
                return new ChatResponse
                {
                    Success = true,
                    UsedAI = false,
                    ConversationId = context.ConversationId,
                    Reply = "Mình chưa hiểu ý bạn. Bạn thử hỏi rõ hơn như: giá Vision bao nhiêu, còn Air Blade không, hoặc tư vấn xe cho nữ tầm 40 triệu nhé."
                };
            }

            if (context.EffectiveIntent?.IsAck == true)
            {
                return new ChatResponse
                {
                    Success = true,
                    UsedAI = false,
                    ConversationId = context.ConversationId,
                    Reply = "Bạn muốn mình hỗ trợ tiếp theo hướng nào: tra giá xe, kiểm tra tồn kho, so sánh xe hay tư vấn mẫu phù hợp?"
                };
            }

            if (string.Equals(flowType, ChatFlowType.OrderLookup, StringComparison.OrdinalIgnoreCase))
            {
                return await _orderLookupFlowService.HandleAsync(
                    context.Request,
                    context.NormalizedMessage);
            }
            if (string.Equals(flowType, ChatFlowType.ProductLookup, StringComparison.OrdinalIgnoreCase))
            {
                return await _productLookupFlowService.HandleAsync(
                    context.ConversationId,
                    context.NormalizedMessage,
                    context.EffectiveIntent,
                    context.ExistingProfile);
            }

            // QUAN TRỌNG:
            // Compare phải đứng trước LooksLikeUnknownBrand.
            // Nếu không, các câu follow-up kiểu "nếu đi làm thì chọn xe nào"
            // có thể bị hiểu nhầm là thiếu hãng và trả fallback sai.
            if (string.Equals(flowType, ChatFlowType.Compare, StringComparison.OrdinalIgnoreCase))
            {
                return await _compareService.CompareAsync(
                    context.ConversationId,
                    context.NormalizedMessage,
                    context.EffectiveIntent,
                    context.ExistingProfile);
            }

            if (string.Equals(flowType, ChatFlowType.RecommendationFollowUp, StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogInformation("Executing RECOMMENDATION_FOLLOW_UP flow");

                return await _recommendationFollowUpService.HandleAsync(
                    context.ConversationId,
                    context.NormalizedMessage,
                    context.EffectiveIntent,
                    context.ExistingProfile);
            }

            if (LooksLikeUnknownBrand(context.NormalizedMessage, context.EffectiveIntent))
            {
                _clarificationStateService.SetPending(
                    context.ConversationId,
                    $"UNKNOWN_BRAND::{context.NormalizedMessage}");

                return new ChatResponse
                {
                    Success = true,
                    UsedAI = false,
                    ConversationId = context.ConversationId,
                    Reply = "Mình chưa nhận ra hãng bạn đang nhập 🤔\n\n" +
                            "Bạn kiểm tra lại giúp mình tên hãng nhé.\n" +
                            "Ví dụ: **Honda, Yamaha, Suzuki, SYM, Piaggio**.\n\n" +
                            "Hoặc bạn có thể nhập lại, mình sẽ tư vấn ngay 👍"
                };
            }
            if (string.Equals(flowType, ChatFlowType.ProductSearch, StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogInformation("Executing PRODUCT_SEARCH flow");

                return await _productSearchFlowService.HandleAsync(
                    context.ConversationId,
                    context.NormalizedMessage,
                    context.EffectiveIntent,
                    context.ExistingProfile);
            }

            if (string.Equals(flowType, ChatFlowType.Refinement, StringComparison.OrdinalIgnoreCase))
            {
                if (ShouldAskScopeBeforeRetryAfterExclusion(context))
                {
                    _clarificationStateService.SetPending(
                        context.ConversationId,
                        "RETRY_AFTER_EXCLUSION_NEEDS_SCOPE");

                    return new ChatResponse
                    {
                        Success = true,
                        UsedAI = false,
                        ConversationId = context.ConversationId,
                        Reply =
                            "Mình đã đổi sang vài phương án khác ở lượt trước. Nếu tư vấn lại tiếp mà không có tiêu chí mới thì kết quả dễ bị lan sang các mẫu khá xa nhu cầu.\n\n" +
                            "Bạn muốn mình xử lý theo hướng nào?\n" +
                            "- **Nới rộng tiêu chí** để tìm thêm mẫu khác\n" +
                            "- **Giữ danh sách trên** và chọn giúp 1 mẫu phù hợp nhất\n" +
                            "- Hoặc bạn nói thêm **hãng, loại xe, tầm giá** muốn ưu tiên"
                    };
                }

                return await _refinementService.HandleAsync(
                    context.ConversationId,
                    context.NormalizedMessage,
                    context.EffectiveIntent,
                    context.ExistingProfile);
            }

            if (context.FinalRouting?.Reason == "Excluded brand not present in current recommendation list")
            {
                return new ChatResponse
                {
                    Success = true,
                    UsedAI = false,
                    ConversationId = context.ConversationId,
                    Reply = "Trong các mẫu mình vừa gợi ý hiện chưa có hãng đó. Bạn muốn mình loại thêm hãng nào khác, hay tư vấn lại theo tiêu chí mới?"
                };
            }

            if (string.Equals(flowType, ChatFlowType.Recommendation, StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogInformation("Executing RECOMMENDATION flow without RAG context");

                return await _recommendationFlowService.HandleAsync(
                    context.ConversationId,
                    context.NormalizedMessage,
                    context.EffectiveIntent,
                    context.ExistingProfile,
                    ragContext: null);
            }

            return null;
        }
        private static string BuildFallbackPrompt(
    string normalizedMessage,
    CustomerPreferenceProfile? profile)
        {
            var profileSummary = profile == null
                ? "Chưa có hồ sơ hội thoại trước đó."
                : $"Ngữ cảnh trước đó: " +
                  $"PreferredBrand={profile.PreferredBrand ?? "null"}, " +
                  $"PreferredCategory={profile.PreferredCategory ?? "null"}, " +
                  $"Target={profile.Target ?? "null"}, " +
                  $"PriceMin={profile.PriceMin?.ToString() ?? "null"}, " +
                  $"PriceMax={profile.PriceMax?.ToString() ?? "null"}, " +
                  $"TargetPrice={profile.TargetPrice?.ToString() ?? "null"}, " +
                  $"ActiveFlow={profile.ActiveFlow ?? "null"}.";

            return
 $@"Bạn là chatbot tư vấn xe máy cho website bán xe.
Hãy trả lời ngắn gọn, đúng trọng tâm, tự nhiên và chỉ trong phạm vi:
- tra cứu giá xe
- kiểm tra tồn kho
- tư vấn chọn xe
- so sánh xe
- tra cứu đơn hàng
- hướng dẫn gặp nhân viên khi người dùng hỏi về bảo hành, lỗi xe, đổi trả, giao hàng, thanh toán hoặc khiếu nại

Nếu người dùng hỏi về bảo hành, lỗi xe, đổi trả, giao hàng, thanh toán hoặc khiếu nại:
- không được nói “mình không hỗ trợ”
- hãy trả lời đồng cảm, ngắn gọn
- hướng người dùng bấm “Gặp nhân viên” để được kiểm tra chi tiết
- không tự cam kết bảo hành, hoàn tiền hoặc xử lý đơn nếu không có dữ liệu

Nếu tin nhắn thật sự ngoài phạm vi xe máy, sản phẩm, tồn kho, so sánh xe, đơn hàng hoặc hỗ trợ sau bán:
- hãy nói lịch sự rằng bạn chỉ hỗ trợ trong phạm vi website bán xe máy.

Nếu tin nhắn vô nghĩa, quá mơ hồ hoặc không đủ để hiểu:
- không được tự suy diễn theo ngữ cảnh cũ
- hãy yêu cầu người dùng nói lại rõ hơn.

Chỉ dùng ngữ cảnh hội thoại cũ khi tin nhắn hiện tại thật sự là follow-up rõ ràng.
Không bịa thông tin tồn kho, giá hay đơn hàng nếu không chắc.
Ưu tiên trả lời bằng tiếng Việt thân thiện.

{profileSummary}

Tin nhắn người dùng: {normalizedMessage}";
        }

        private static void ApplySemanticPolicyUnderstanding(
            ParsedIntent intent,
            SemanticResult? semanticResult)
        {
            if (intent == null || semanticResult == null || semanticResult.IsFallback)
                return;
            if (intent.IsDirectProductLookup ||
    string.Equals(intent.IntentType, "product_lookup", StringComparison.OrdinalIgnoreCase) ||
    string.Equals(intent.RouteFlow, ChatFlowType.ProductLookup, StringComparison.OrdinalIgnoreCase) ||
    string.Equals(intent.FollowUpType, "lookup_followup", StringComparison.OrdinalIgnoreCase) ||
    string.Equals(intent.LookupTargetType, "product", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (!IsPolicyOrServiceIntent(semanticResult.Intent))
                return;

            intent.IntentType = semanticResult.Intent;
            intent.RouteFlow = semanticResult.Intent;
            intent.IsProductSearch = false;
            intent.IsOpenRecommendation = false;
            intent.IsDirectProductLookup = false;
            intent.HasDeterministicProductIntent = false;
            intent.IsFollowUp = false;

            if (!string.IsNullOrWhiteSpace(semanticResult.PolicySlot))
                intent.PolicySlot = semanticResult.PolicySlot;

            if (!string.IsNullOrWhiteSpace(semanticResult.Brand))
                intent.Brand = semanticResult.Brand;

            if (!string.IsNullOrWhiteSpace(semanticResult.LookupField))
                intent.LookupField = semanticResult.LookupField;

            if (semanticResult.MentionedProducts?.Count > 0)
            {
                intent.MentionedProducts = semanticResult.MentionedProducts
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
        }

        private static bool IsPolicyOrServiceIntent(ParsedIntent? intent)
        {
            return IsPolicyOrServiceIntent(intent?.IntentType) ||
                   IsPolicyOrServiceIntent(intent?.RouteFlow);
        }

        private static bool IsPolicyOrServiceIntent(string? intentType)
        {
            return string.Equals(intentType, ChatFlowType.ServiceInfo, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(intentType, ChatFlowType.PolicyInfo, StringComparison.OrdinalIgnoreCase);
        }

        private static string BuildRagSemanticQuery(
            string normalizedMessage,
            ParsedIntent? intent,
            CustomerPreferenceProfile? profile,
            SemanticResult? semanticResult = null)
        {
            var parts = new List<string>();

            if (!string.IsNullOrWhiteSpace(semanticResult?.NormalizedMeaning))
                parts.Add(semanticResult.NormalizedMeaning);

            if (!string.IsNullOrWhiteSpace(semanticResult?.PolicySlot))
                parts.Add(semanticResult.PolicySlot);

            if (!string.IsNullOrWhiteSpace(intent?.PolicySlot))
                parts.Add(intent.PolicySlot);

            if (intent?.MentionedProducts != null && intent.MentionedProducts.Count > 0)
                parts.AddRange(intent.MentionedProducts.Where(x => !string.IsNullOrWhiteSpace(x)));

            var referencedProduct = ResolveReferencedProductForPolicyQuery(normalizedMessage, intent, profile);
            if (!string.IsNullOrWhiteSpace(referencedProduct))
                parts.Add(referencedProduct);

            if (!string.IsNullOrWhiteSpace(semanticResult?.Brand))
                parts.Add(semanticResult.Brand);

            if (!string.IsNullOrWhiteSpace(intent?.Brand))
                parts.Add(intent.Brand);

            if (!string.IsNullOrWhiteSpace(intent?.LookupField))
                parts.Add(intent.LookupField);

            if (!string.IsNullOrWhiteSpace(normalizedMessage))
                parts.Add(normalizedMessage);

            var previousMeaning = profile?.LastSemanticMeaning;
            if (!string.IsNullOrWhiteSpace(previousMeaning) &&
                LooksLikeShortPolicyFollowUp(normalizedMessage))
            {
                parts.Add(previousMeaning);
            }

            return string.Join(' ', parts)
                .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Aggregate(new List<string>(), (acc, term) =>
                {
                    if (!acc.Contains(term, StringComparer.OrdinalIgnoreCase))
                        acc.Add(term);
                    return acc;
                })
                .DefaultIfEmpty(normalizedMessage ?? string.Empty)
                .Aggregate((left, right) => $"{left} {right}")
                .Trim();
        }

        private static bool LooksLikeShortPolicyFollowUp(string? normalizedMessage)
        {
            if (string.IsNullOrWhiteSpace(normalizedMessage))
                return false;

            var words = normalizedMessage
                .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Length;

            return words <= 5;
        }

        private static string? ResolveReferencedProductForPolicyQuery(
            string? normalizedMessage,
            ParsedIntent? intent,
            CustomerPreferenceProfile? profile)
        {
            if (intent?.MentionedProducts != null && intent.MentionedProducts.Count > 0)
                return intent.MentionedProducts.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));

            if (!LooksLikeProductReference(normalizedMessage) || profile == null)
                return null;

            if (!string.IsNullOrWhiteSpace(profile.LastLookupProductName))
                return profile.LastLookupProductName;

            if (!string.IsNullOrWhiteSpace(profile.LastResolvedProductName))
                return profile.LastResolvedProductName;

            if (profile.LastMentionedProducts != null && profile.LastMentionedProducts.Count > 0)
                return profile.LastMentionedProducts.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));

            if (profile.LastRecommendedProducts != null && profile.LastRecommendedProducts.Count > 0)
                return profile.LastRecommendedProducts.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));

            if (profile.CurrentRecommendedProducts != null && profile.CurrentRecommendedProducts.Count > 0)
                return profile.CurrentRecommendedProducts.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));

            return null;
        }
        private static bool LooksLikeCompareFollowUpInActiveCompareContext(string message, ParsedIntent intent)
        {
            var text = NormalizeText(message);

            if (string.Equals(intent.FollowUpType, "compare_feature", StringComparison.OrdinalIgnoreCase))
                return true;

            if (text.Contains("xe nao") ||
                text.Contains("mau nao") ||
                text.Contains("con nao") ||
                text.Contains("cai nao"))
            {
                return text.Contains("hon") ||
                       text.Contains("may khoe") ||
                       text.Contains("khoe") ||
                       text.Contains("manh") ||
                       text.Contains("re") ||
                       text.Contains("de di") ||
                       text.Contains("tiet kiem") ||
                       text.Contains("di lam") ||
                       text.Contains("di hoc") ||
                       text.Contains("hop nu") ||
                       text.Contains("hop nam") ||
                       text.Contains("chon");
            }

            return false;
        }
        private static bool LooksLikeProductReference(string? message)
        {
            if (string.IsNullOrWhiteSpace(message))
                return false;

            var text = message.Trim().ToLowerInvariant();
            return text.Contains("xe này") ||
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
                   text.Contains("con này") ||
                   text.Contains("con nay") ||
                   text.Contains("con đó") ||
                   text.Contains("con do");
        }
    
        private static ClarificationResolution ResolveClarificationReply(
    string userReply,
    string pendingNormalizedMessage)
        {
            var text = (userReply ?? string.Empty).Trim().ToLowerInvariant();

            var confirmWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "đúng",
        "dung",
        "đúng rồi",
        "dung roi",
        "đúng đó",
        "dung do",
        "phải",
        "phai",
        "phải rồi",
        "phai roi",
        "ok",
        "oke",
        "đúng nhé",
        "dung nhe",
        "chuẩn",
        "chuan"
    };

            var rejectWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "không",
        "khong",
        "không đúng",
        "khong dung",
        "sai",
        "sai rồi",
        "sai roi",
        "không phải",
        "khong phai",
        "không đúng rồi",
        "khong dung roi"
    };

            if (confirmWords.Contains(text))
            {
                return ClarificationResolution.Confirm(pendingNormalizedMessage);
            }

            if (rejectWords.Contains(text))
            {
                return ClarificationResolution.Reject();
            }

            if (!string.IsNullOrWhiteSpace(text) &&
     text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length <= 8)
            {
                var merged = $"{pendingNormalizedMessage} {userReply.Trim()}".Trim();
                return ClarificationResolution.Expand(merged);
            }

            return ClarificationResolution.Reject();

        }
        private sealed class ClarificationRequiredException : Exception
        {
            public ClarificationRequiredException(string message) : base(message)
            {
            }
        }
        private sealed class ClarificationResolution
        {
            public bool IsConfirmed { get; private set; }
            public bool IsRejected { get; private set; }
            public string? ResolvedMessage { get; private set; }

            public static ClarificationResolution Confirm(string resolvedMessage)
                => new ClarificationResolution
                {
                    IsConfirmed = true,
                    ResolvedMessage = resolvedMessage
                };

            public static ClarificationResolution Reject()
                => new ClarificationResolution
                {
                    IsRejected = true
                };

            public static ClarificationResolution Expand(string resolvedMessage)
                => new ClarificationResolution
                {
                    ResolvedMessage = resolvedMessage
                };

            public static ClarificationResolution None()
                => new ClarificationResolution();
        }
        private async Task<(bool Handled, ChatResponse? Response)> TryHandlePendingClarificationAsync(
     ChatRequest request,
     string conversationId,
     long elapsedMs)
        {
            var originalMessage = request.Message?.Trim() ?? string.Empty;
            var pendingClarification = _clarificationStateService.GetPending(conversationId);

            if (string.IsNullOrWhiteSpace(pendingClarification))
                return (false, null);
            if (pendingClarification.StartsWith("UNKNOWN_BRAND::", StringComparison.OrdinalIgnoreCase))
            {
                _clarificationStateService.Clear(conversationId);
                return (false, null);
            }
            if (pendingClarification.StartsWith("COMPARE_MISSING_PRODUCT::", StringComparison.OrdinalIgnoreCase))
            {
                var firstProduct = pendingClarification
                    .Replace("COMPARE_MISSING_PRODUCT::", "", StringComparison.OrdinalIgnoreCase)
                    .Trim();

                if (string.IsNullOrWhiteSpace(firstProduct))
                {
                    _clarificationStateService.Clear(conversationId);
                    return (false, null);
                }

                var reply = NormalizeText(originalMessage);

                bool userChangedToLookup =
                    reply.Contains("gia") ||
                    reply.Contains("bao nhieu") ||
                    reply.Contains("con hang") ||
                    reply.Contains("ton kho") ||
                    reply.Contains("chi tiet") ||
                    reply.Contains("thong tin") ||
                    reply.Contains("bao nhieu cc");

                bool userChangedToNewIntent =
                    userChangedToLookup ||
                    reply.Contains("tu van") ||
                    reply.Contains("goi y") ||
                    reply.Contains("don hang") ||
                    reply.Contains("tra cuu");

                if (userChangedToNewIntent)
                {
                    _clarificationStateService.Clear(conversationId);
                    return (false, null);
                }

                bool userSentFullCompareRequest =
                    reply.Contains("so sanh") ||
                    reply.Contains(" so voi ") ||
                    reply.Contains(" voi ") ||
                    Regex.IsMatch(
                        reply,
                        @"\b(?:xe|mau|con)?\s*(?:thu\s*)?(?:[1-5]|nhat|hai|ba|tu|nam)\b",
                        RegexOptions.IgnoreCase);

                if (userSentFullCompareRequest)
                {
                    _clarificationStateService.Clear(conversationId);
                    return (false, null);
                }

                request.Message = $"so sánh {firstProduct} với {originalMessage}";
                _clarificationStateService.Clear(conversationId);
                return (false, null);
            }

            if (pendingClarification.StartsWith("AMBIGUOUS_COMPARE_EXCLUSION::", StringComparison.OrdinalIgnoreCase))
            {
                var parts = pendingClarification.Split("::CTX::");

                var originalExcludedMessage = parts[0]
                    .Replace("AMBIGUOUS_COMPARE_EXCLUSION::", "", StringComparison.OrdinalIgnoreCase)
                    .Trim();

                var previousContext = parts.Length > 1 ? parts[1] : "";
                var reply = NormalizeText(originalMessage);

                if (HasExclusionIntentText(originalMessage))
                {
                    var mergedExcludedMessage = $"{originalExcludedMessage} {originalMessage}".Trim();

                    _clarificationStateService.SetPending(
                        conversationId,
                        $"AMBIGUOUS_COMPARE_EXCLUSION::{mergedExcludedMessage}::CTX::{previousContext}");

                    return (true, new ChatResponse
                    {
                        Success = true,
                        UsedAI = false,
                        ConversationId = conversationId,
                        ElapsedMs = elapsedMs,
                        Reply = "Mình đã ghi nhận thêm điều kiện loại trừ đó. Bạn muốn mình **tư vấn lại** theo các điều kiện này, hay **so sánh tiếp** hai mẫu vừa rồi?"
                    });
                }

                if (reply.Contains("tu van") || reply.Contains("goi y") || reply.Contains("loc lai") || reply.Contains("bo hang") || reply.Contains("bo mau"))
                {
                    request.Message = $"tư vấn lại theo tiêu chí trước đó {previousContext} {originalExcludedMessage}".Trim();
                    _clarificationStateService.Clear(conversationId);
                    return (false, null);
                }

                if (reply.Contains("so sanh") || reply.Contains("tiep tuc") || reply.Contains("so sanh tiep"))
                {
                    _clarificationStateService.Clear(conversationId);

                    return (true, new ChatResponse
                    {
                        Success = true,
                        UsedAI = false,
                        ConversationId = conversationId,
                        ElapsedMs = elapsedMs,
                        Reply = "Ok, mình sẽ tiếp tục giữ phần so sánh hai mẫu vừa rồi. Bạn muốn so sánh thêm về giá, độ dễ đi, cốp xe hay mức tiết kiệm xăng?"
                    });
                }

                return (true, new ChatResponse
                {
                    Success = true,
                    UsedAI = false,
                    ConversationId = conversationId,
                    ElapsedMs = elapsedMs,
                    Reply = "Mình cần bạn chọn rõ một hướng nhé: \"tư vấn lại\" để bỏ hãng/mẫu đó khỏi danh sách, hoặc \"so sánh tiếp\" để tiếp tục so sánh hai xe vừa rồi."
                });
            }

            if (pendingClarification.StartsWith("AMBIGUOUS_BUDGET_EXPAND_AFTER_COMPARE::", StringComparison.OrdinalIgnoreCase))
            {
                var reply = NormalizeText(originalMessage);

                if (reply.Contains("tu van") || reply.Contains("tu van them") ||
    reply.Contains("goi y") || reply.Contains("them mau") ||
    reply.Contains("xe khac") || reply.Contains("mau khac") ||
    reply.Contains("noi ngan sach") || reply.Contains("cao hon") ||
    reply.Contains("xem") || reply.Contains("xem them"))
                {
                    var profile = await _conversationPreferenceService.GetAsync(conversationId);

                    decimal anchorPrice = 30_000_000m;

                    if (profile != null)
                    {
                        if (profile.TargetPrice.HasValue)
                            anchorPrice = profile.TargetPrice.Value;
                        else if (profile.PriceMax.HasValue)
                            anchorPrice = profile.PriceMax.Value;
                        else if (profile.LastRecommendedProducts?.Count > 0)
                            anchorPrice = 30_000_000m;

                        ClearCompareContextIfNeeded(profile);

                        profile.HasActiveRecommendationContext = true;
                        profile.ActiveFlow = ChatFlowType.Recommendation;

                        profile.PriceMin = anchorPrice + 1_000_000m;
                        profile.PriceMax = anchorPrice + 10_000_000m; 
                        profile.TargetPrice = anchorPrice + 5_000_000m;
                        profile.FilterType = PriceFilterType.Range;
                    }

                    request.Message =
                        $"tư vấn thêm mẫu xe khác trong khoảng {(anchorPrice + 1_000_000m):0} đến {(anchorPrice + 15_000_000m):0} VNĐ, không lấy lại các mẫu vừa tư vấn";

                    _clarificationStateService.Clear(conversationId);
                    return (false, null);
                }

                if (reply.Contains("so sanh") || reply.Contains("so sanh tiep") ||
                    reply.Contains("tiep tuc") || reply.Contains("giu so sanh"))
                {
                    _clarificationStateService.Clear(conversationId);

                    return (true, new ChatResponse
                    {
                        Success = true,
                        UsedAI = false,
                        ConversationId = conversationId,
                        ElapsedMs = elapsedMs,
                        Reply = "Ok, mình sẽ tiếp tục phần so sánh hai mẫu vừa rồi. Bạn muốn so sánh thêm về **giá**, **độ dễ đi**, **kiểu dáng**, **độ bền** hay **đi phố**?"
                    });
                }

                return (true, new ChatResponse
                {
                    Success = true,
                    UsedAI = false,
                    ConversationId = conversationId,
                    ElapsedMs = elapsedMs,
                    Reply = "Mình cần bạn chọn rõ một hướng nhé: **tư vấn thêm** để nới ngân sách tìm xe khác, hoặc **so sánh tiếp** để tiếp tục so sánh hai mẫu vừa rồi."
                });
            }
            if (pendingClarification.StartsWith("RETRY_AFTER_EXCLUSION_NEEDS_SCOPE", StringComparison.OrdinalIgnoreCase))
            {
                var reply = NormalizeText(originalMessage);

                if (reply.Contains("noi rong") ||
                    reply.Contains("tim them") ||
                    reply.Contains("mau khac") ||
                    reply.Contains("xe khac") ||
                    reply.Contains("hang khac") ||
                    reply.Contains("loai khac"))
                {
                    request.Message = "tư vấn thêm mẫu khác, có thể nới rộng tiêu chí nhưng vẫn tránh các hãng hoặc mẫu tôi đã loại";
                    _clarificationStateService.Clear(conversationId);
                    return (false, null);
                }

                if (reply.Contains("chon giup") ||
                    reply.Contains("chon 1") ||
                    reply.Contains("chot") ||
                    reply.Contains("mau phu hop nhat") ||
                    reply.Contains("xe phu hop nhat") ||
                    reply.Contains("giu danh sach"))
                {
                    request.Message = "chọn giúp 1 xe phù hợp nhất trong danh sách vừa gợi ý";
                    _clarificationStateService.Clear(conversationId);
                    return (false, null);
                }

                if (reply.Contains("tu dau") || reply.Contains("reset") || reply.Contains("bo tieu chi cu"))
                {
                    request.Message = "tư vấn lại từ đầu";
                    _clarificationStateService.Clear(conversationId);
                    return (false, null);
                }

                _clarificationStateService.Clear(conversationId);
                return (false, null);
            }
            var clarificationResolution = ResolveClarificationReply(originalMessage, pendingClarification);

            if (clarificationResolution.IsConfirmed)
            {
                request.Message = clarificationResolution.ResolvedMessage!;
                _clarificationStateService.Clear(conversationId);
                return (false, null);
            }

            if (clarificationResolution.IsRejected)
            {
                _clarificationStateService.Clear(conversationId);

                return (true, new ChatResponse
                {
                    Success = true,
                    UsedAI = false,
                    ConversationId = conversationId,
                    ElapsedMs = elapsedMs,
                    Reply = "Không sao nhé. Bạn hãy nhập lại giúp mình tên xe hoặc câu hỏi rõ hơn một chút, ví dụ: \"Honda Vision giá bao nhiêu\" hoặc \"xe ga cho nữ khoảng 40 triệu\"."
                });
            }

            if (!string.IsNullOrWhiteSpace(clarificationResolution.ResolvedMessage))
            {
                request.Message = clarificationResolution.ResolvedMessage!;
                _clarificationStateService.Clear(conversationId);
            }

            return (false, null);
        }
        private async Task<ParsedIntent> ParseIntentAsync(
    string normalizedMessage,
    CustomerPreferenceProfile? existingProfile)
        {
            var parsedIntent = await ParseBaseIntentAsync(normalizedMessage);

            ApplyPriceIntent(parsedIntent, normalizedMessage);
            if (LooksLikeStrongPolicyQuestion(normalizedMessage))
            {
                parsedIntent.IntentType = "rag_policy";
                parsedIntent.RouteFlow = ChatFlowType.RagPolicy;
                parsedIntent.IsFollowUp = false;
                parsedIntent.FollowUpType = null;
                parsedIntent.IsDirectProductLookup = false;
                parsedIntent.IsProductSearch = false;
                parsedIntent.IsOpenRecommendation = false;
                parsedIntent.IsOutOfScope = false;
                parsedIntent.IsNoise = false;
                parsedIntent.IsAck = false;
                parsedIntent.IsGreeting = false;
                return parsedIntent;
            }
            bool hasRecommendationContextForRanking =
    existingProfile?.HasActiveRecommendationContext == true ||
    existingProfile?.CurrentRecommendedProducts?.Count > 0 ||
    existingProfile?.LastRecommendedProducts?.Count > 0 ||
    existingProfile?.BaseRecommendedProducts?.Count > 0;

            if (hasRecommendationContextForRanking &&
    !LooksLikeRelativeAlternativeRequest(normalizedMessage) &&
    LooksLikeRankingFromCurrentRecommendationList(normalizedMessage))
            {
                parsedIntent.IntentType = "followup";
                parsedIntent.RouteFlow = ChatFlowType.RecommendationFollowUp;
                parsedIntent.IsFollowUp = true;
                parsedIntent.FollowUpType = "rank_current_list";
                parsedIntent.IsProductRankingQuery = true;
                parsedIntent.ProductRankingType = ResolveRankingType(normalizedMessage);

                parsedIntent.IsProductSearch = false;
                parsedIntent.IsDirectProductLookup = false;
                parsedIntent.IsOpenRecommendation = false;
                parsedIntent.IsDirectCompare = false;
                parsedIntent.LookupField = null;
                parsedIntent.LookupTargetType = null;
                parsedIntent.Brand = null;
                parsedIntent.Category = null;
                parsedIntent.MentionedProducts.Clear();

                return parsedIntent;
            }
            if (LooksLikeStockRankingQuestion(normalizedMessage))
            {
                parsedIntent.IntentType = "product_search";
                parsedIntent.RouteFlow = ChatFlowType.ProductSearch;
                parsedIntent.IsProductSearch = true;
                parsedIntent.IsOpenRecommendation = false;
                parsedIntent.IsDirectProductLookup = false;
                parsedIntent.IsFollowUp = false;
                parsedIntent.FollowUpType = null;
                parsedIntent.LookupTargetType = "stock_ranking";
                parsedIntent.LookupField = "stock";
                parsedIntent.HasDeterministicProductIntent = true;

                return parsedIntent;
            }
            if (LooksLikeOtherBrandQuestionText(normalizedMessage))
            {
                bool hasRecommendationContext =
                    existingProfile?.HasActiveRecommendationContext == true ||
                    existingProfile?.CurrentRecommendedProducts?.Count > 0 ||
                    existingProfile?.LastRecommendedProducts?.Count > 0 ||
                    existingProfile?.BaseRecommendedProducts?.Count > 0;

                parsedIntent.IsDirectProductLookup = false;
                parsedIntent.IsProductSearch = false;
                parsedIntent.IsOpenRecommendation = false;
                parsedIntent.LookupField = null;
                parsedIntent.LookupTargetType = null;
                parsedIntent.Brand = null;
                parsedIntent.Category = null;
                parsedIntent.MentionedProducts.Clear();

                if (hasRecommendationContext)
                {
                    parsedIntent.IntentType = "refine";
                    parsedIntent.RouteFlow = ChatFlowType.Refinement;
                    parsedIntent.IsFollowUp = true;
                    parsedIntent.FollowUpType = "other_brand";
                    parsedIntent.KeepConstraints = true;
                    parsedIntent.ExcludePreviousProducts = true;
                    parsedIntent.HasNarrowRefinementSignal = true;
                    parsedIntent.HasDeterministicProductIntent = true;

                    parsedIntent.Target ??= existingProfile?.Target;
                    parsedIntent.PrefersFemaleStyle |= existingProfile?.PrefersFemaleStyle == true;
                    parsedIntent.PrefersMaleStyle |= existingProfile?.PrefersMaleStyle == true;
                    parsedIntent.WantsEasyControl |= existingProfile?.WantsEasyControl == true;
                    parsedIntent.NeedsLowSeat |= existingProfile?.NeedsLowSeat == true;
                    parsedIntent.WantsFuelSaving |= existingProfile?.WantsFuelSaving == true;
                    parsedIntent.WantsLargeStorage |= existingProfile?.WantsLargeStorage == true;
                    parsedIntent.ForWork |= existingProfile?.ForWork == true;
                    parsedIntent.ForSchool |= existingProfile?.ForSchool == true;

                    foreach (var style in existingProfile?.RequestedStyles ?? new HashSet<string>())
                        parsedIntent.RequestedStyles.Add(style);

                    var sourceProducts = new List<string>();

                    if (existingProfile?.CurrentRecommendedProducts?.Count > 0)
                        sourceProducts.AddRange(existingProfile.CurrentRecommendedProducts);

                    if (existingProfile?.LastRecommendedProducts?.Count > 0)
                        sourceProducts.AddRange(existingProfile.LastRecommendedProducts);

                    foreach (var product in sourceProducts.Distinct(StringComparer.OrdinalIgnoreCase))
                    {
                        if (!string.IsNullOrWhiteSpace(product))
                            parsedIntent.ExcludedProducts.Add(product);
                    }

                    return parsedIntent;
                }

                parsedIntent.IntentType = "unknown";
                parsedIntent.RouteFlow = ChatFlowType.Unknown;
                parsedIntent.IsFollowUp = false;
                parsedIntent.FollowUpType = null;
                parsedIntent.HasDeterministicProductIntent = true;

                return parsedIntent;
            }

            if (LooksLikePickBestFromRecommendation(normalizedMessage, existingProfile))
            {
                parsedIntent.IntentType = "followup";
                parsedIntent.RouteFlow = ChatFlowType.RecommendationFollowUp;
                parsedIntent.IsFollowUp = true;
                parsedIntent.FollowUpType = "pick_best";

                parsedIntent.IsOutOfScope = false;
                parsedIntent.IsNoise = false;
                parsedIntent.IsDirectProductLookup = false;
                parsedIntent.IsProductSearch = false;
                parsedIntent.LookupField = null;
                parsedIntent.LookupTargetType = null;

                return parsedIntent;
            }
            if (LooksLikeShopBrandInventoryQuestion(normalizedMessage))
            {
                parsedIntent.IntentType = "product_search";
                parsedIntent.RouteFlow = ChatFlowType.ProductSearch;
                parsedIntent.IsProductSearch = true;
                parsedIntent.IsDirectProductLookup = false;
                parsedIntent.IsOpenRecommendation = false;
                parsedIntent.IsFollowUp = false;
                parsedIntent.FollowUpType = null;
                parsedIntent.LookupField = null;
                parsedIntent.LookupTargetType = "brand_inventory";
                parsedIntent.HasDeterministicProductIntent = true;

                parsedIntent.Brand = null;
                parsedIntent.Category = null;
                parsedIntent.MentionedProducts.Clear();

                return parsedIntent;
            }
            if (LooksLikeOtherBrandSearch(normalizedMessage, existingProfile))
            {
                bool hasRecommendationContext =
                    existingProfile?.HasActiveRecommendationContext == true &&
                    (
                        existingProfile.CurrentRecommendedProducts?.Count > 0 ||
                        existingProfile.LastRecommendedProducts?.Count > 0 ||
                        existingProfile.BaseRecommendedProducts?.Count > 0
                    );

                if (hasRecommendationContext)
                {
                    parsedIntent.IntentType = "refine";
                    parsedIntent.RouteFlow = ChatFlowType.Refinement;
                    parsedIntent.IsProductSearch = false;
                    parsedIntent.IsDirectProductLookup = false;
                    parsedIntent.IsOpenRecommendation = false;
                    parsedIntent.IsFollowUp = true;
                    parsedIntent.FollowUpType = "other_brand";
                    parsedIntent.KeepConstraints = true;
                    parsedIntent.ExcludePreviousProducts = true;
                    parsedIntent.LookupField = null;
                    parsedIntent.LookupTargetType = null;

                    parsedIntent.Brand = null;
                    parsedIntent.MentionedProducts.Clear();

                    // Giữ lại tiêu chí mềm cũ: nữ, dễ đi, tiết kiệm, cốp rộng...
                    parsedIntent.Target ??= existingProfile.Target;
                    parsedIntent.PrefersFemaleStyle |= existingProfile.PrefersFemaleStyle;
                    parsedIntent.PrefersMaleStyle |= existingProfile.PrefersMaleStyle;
                    parsedIntent.WantsEasyControl |= existingProfile.WantsEasyControl;
                    parsedIntent.NeedsLowSeat |= existingProfile.NeedsLowSeat;
                    parsedIntent.WantsFuelSaving |= existingProfile.WantsFuelSaving;
                    parsedIntent.WantsLargeStorage |= existingProfile.WantsLargeStorage;
                    parsedIntent.ForWork |= existingProfile.ForWork;
                    parsedIntent.ForSchool |= existingProfile.ForSchool;

                    foreach (var style in existingProfile.RequestedStyles)
                        parsedIntent.RequestedStyles.Add(style);

                    var sourceProducts = new List<string>();

                    if (existingProfile.CurrentRecommendedProducts?.Count > 0)
                        sourceProducts.AddRange(existingProfile.CurrentRecommendedProducts);

                    if (existingProfile.LastRecommendedProducts?.Count > 0)
                        sourceProducts.AddRange(existingProfile.LastRecommendedProducts);

                    foreach (var product in sourceProducts.Distinct(StringComparer.OrdinalIgnoreCase))
                    {
                        if (!string.IsNullOrWhiteSpace(product))
                            parsedIntent.ExcludedProducts.Add(product);
                    }

                    return parsedIntent;
                }
                parsedIntent.IntentType = "product_search";
                parsedIntent.RouteFlow = ChatFlowType.ProductSearch;
                parsedIntent.IsProductSearch = true;
                parsedIntent.IsDirectProductLookup = false;
                parsedIntent.IsOpenRecommendation = false;
                parsedIntent.IsFollowUp = false;
                parsedIntent.FollowUpType = null;
                parsedIntent.LookupField = null;
                parsedIntent.LookupTargetType = "other_brand_catalog";

                parsedIntent.Brand = null;
                parsedIntent.MentionedProducts.Clear();

                return parsedIntent;
            }
            if (LooksLikeInstallmentPolicyQuestion(normalizedMessage) ||
    LooksLikeServicePolicyQuestion(normalizedMessage))
            {
                parsedIntent.IntentType = "rag_policy";
                parsedIntent.RouteFlow = ChatFlowType.RagPolicy;
                parsedIntent.IsFollowUp = false;
                parsedIntent.FollowUpType = null;
                parsedIntent.IsOutOfScope = false;
                parsedIntent.IsNoise = false;
                parsedIntent.IsAck = false;
                parsedIntent.IsGreeting = false;
                return parsedIntent;
            }
            if (LooksLikeGeneralPolicyQuestion(normalizedMessage))
            {
                parsedIntent.IntentType = "rag_policy";
                parsedIntent.RouteFlow = ChatFlowType.RagPolicy;
                parsedIntent.IsFollowUp = false;
                parsedIntent.FollowUpType = null;
                parsedIntent.IsOutOfScope = false;
                parsedIntent.IsNoise = false;
                parsedIntent.IsAck = false;
                parsedIntent.IsGreeting = false;
                parsedIntent.IsOpenRecommendation = false;
                parsedIntent.HasFreshConsultationSignal = false;
                return parsedIntent;
            }
            bool isPickBestIntent =
    string.Equals(parsedIntent.FollowUpType, "pick_best", StringComparison.OrdinalIgnoreCase) ||
    string.Equals(parsedIntent.RouteFlow, ChatFlowType.RecommendationFollowUp, StringComparison.OrdinalIgnoreCase);

            if (!isPickBestIntent &&
    !LooksLikeCatalogInventoryQuestion(normalizedMessage) &&
    !LooksLikeOrdinalCompareRequest(NormalizeText(normalizedMessage)) &&
    LooksLikeLookupFollowUpByText(normalizedMessage, existingProfile))
            {
                parsedIntent.IntentType = "product_lookup";
                parsedIntent.RouteFlow = ChatFlowType.ProductLookup;
                parsedIntent.IsDirectProductLookup = true;
                parsedIntent.IsProductSearch = false;
                parsedIntent.IsOpenRecommendation = false;
                parsedIntent.IsFollowUp = true;
                parsedIntent.FollowUpType = "lookup_followup";
                parsedIntent.LookupTargetType = "product";
                parsedIntent.LookupField = InferLookupFieldFromText(normalizedMessage);
                parsedIntent.IsOutOfScope = false;
                parsedIntent.IsNoise = false;
                return parsedIntent;
            }
            var ordinalCompareIntent = TryBuildOrdinalCompareIntent(
    normalizedMessage,
    existingProfile);

            if (ordinalCompareIntent != null)
            {
                return ordinalCompareIntent;
            }
            if (LooksLikeSimplePolicyQuestion(normalizedMessage))
            {
                parsedIntent.IntentType = ChatFlowType.PolicyInfo;
                parsedIntent.RouteFlow = ChatFlowType.PolicyInfo;
                parsedIntent.PolicySlot = DetectPolicySlot(normalizedMessage);

                parsedIntent.IsFollowUp = false;
                parsedIntent.FollowUpType = null;
                parsedIntent.IsOutOfScope = false;
                parsedIntent.IsNoise = false;
                parsedIntent.IsProductSearch = false;
                parsedIntent.IsOpenRecommendation = false;
                parsedIntent.IsDirectProductLookup = false;

                return parsedIntent;
            }
            if (LooksLikeInstallmentPolicyQuestion(normalizedMessage))
            {
                parsedIntent.IntentType = "rag_policy";
                parsedIntent.RouteFlow = ChatFlowType.RagPolicy;
                parsedIntent.IsFollowUp = false;
                parsedIntent.FollowUpType = null;
                parsedIntent.IsOutOfScope = false;
                parsedIntent.IsNoise = false;
                return parsedIntent;
            }
            if (LooksLikePurchaseDocumentQuestion(normalizedMessage))
            {
                parsedIntent.IntentType = "rag_policy";
                parsedIntent.RouteFlow = ChatFlowType.RagPolicy;
                parsedIntent.IsFollowUp = false;
                parsedIntent.FollowUpType = null;
                parsedIntent.IsOutOfScope = false;
                parsedIntent.IsNoise = false;
                return parsedIntent;
            }
            if (LooksLikeCompareFeatureFollowUp(normalizedMessage, existingProfile))
            {
                parsedIntent.IntentType = "compare";
                parsedIntent.RouteFlow = ChatFlowType.Compare;
                parsedIntent.IsDirectCompare = true;
                parsedIntent.IsFollowUp = true;
                parsedIntent.FollowUpType = "compare_feature";
                parsedIntent.ComparisonFeature = DetectSimpleCompareFeature(normalizedMessage);
                parsedIntent.IsOutOfScope = false;
                parsedIntent.IsNoise = false;
                return parsedIntent;
            }
            if (LooksLikeOrdinalOnlyCompare(normalizedMessage, existingProfile))
            {
                parsedIntent.IntentType = "compare";
                parsedIntent.RouteFlow = ChatFlowType.Compare;
                parsedIntent.IsDirectCompare = true;
                parsedIntent.IsFollowUp = true;
                parsedIntent.FollowUpType = "compare";
                parsedIntent.HasDeterministicProductIntent = true;
                parsedIntent.IsOutOfScope = false;
                parsedIntent.IsNoise = false;
                return parsedIntent;
            }
            if (LooksLikeBudgetExpansionFollowUp(normalizedMessage, existingProfile))
            {
                parsedIntent.IntentType = "refine";
                parsedIntent.IsFollowUp = true;
                parsedIntent.FollowUpType = "expand";
                parsedIntent.HasExpandRecommendationSignal = true;
                parsedIntent.HasNarrowRefinementSignal = true;
                parsedIntent.IsOutOfScope = false;
                parsedIntent.IsNoise = false;
                return parsedIntent;
            }
            if (LooksLikeRecommendationListCompareRequest(normalizedMessage, existingProfile))
            {
                parsedIntent.IntentType = "compare";
                parsedIntent.RouteFlow = ChatFlowType.Compare;
                parsedIntent.IsDirectCompare = true;
                parsedIntent.IsFollowUp = true;
                parsedIntent.FollowUpType = "compare";
                parsedIntent.HasDeterministicProductIntent = true;
                parsedIntent.IsProductSearch = false;
                parsedIntent.IsDirectProductLookup = false;
                parsedIntent.IsOpenRecommendation = false;
                parsedIntent.LookupField = null;
                parsedIntent.LookupTargetType = null;

                parsedIntent.MentionedProducts.Clear();

                var source = existingProfile?.CurrentRecommendedProducts?.Count > 0
                    ? existingProfile.CurrentRecommendedProducts
                    : existingProfile?.LastRecommendedProducts?.Count > 0
                        ? existingProfile.LastRecommendedProducts
                        : existingProfile?.BaseRecommendedProducts ?? new List<string>();

                foreach (var name in source.Where(x => !string.IsNullOrWhiteSpace(x))
                                           .Distinct(StringComparer.OrdinalIgnoreCase)
                                           .Take(3))
                {
                    parsedIntent.MentionedProducts.Add(name);
                }

                return parsedIntent;
            }
            if (!ShouldCallLlmIntent(parsedIntent, normalizedMessage, existingProfile))
                return parsedIntent;

            return await EnrichIntentWithLlmAsync(parsedIntent, normalizedMessage, existingProfile);
        }
        private async Task<ParsedIntent> ParseBaseIntentAsync(string normalizedMessage)
        {
            return await _intentParserService.ParseAsync(normalizedMessage);
        }
        private bool ShouldCallLlmIntent(
      ParsedIntent parsedIntent,
      string normalizedMessage,
      CustomerPreferenceProfile? existingProfile)
        {
            if (string.IsNullOrWhiteSpace(normalizedMessage) || parsedIntent == null)
                return false;
            if (LooksLikeRecommendationListCompareRequest(normalizedMessage, existingProfile))
                return false;
            if (LooksLikeGeneralPolicyQuestion(normalizedMessage) ||
    LooksLikeSimplePolicyQuestion(normalizedMessage) ||
    LooksLikeInformationalPolicyQuestion(normalizedMessage) ||
    LooksLikeWarrantyRepairQuestion(normalizedMessage) ||
    LooksLikeServicePolicyQuestion(normalizedMessage))
            {
                return false;
            }
            if (parsedIntent.IsProductRankingQuery ||
    parsedIntent.IsProductCountQuery ||
    parsedIntent.IsProductSearch ||
    string.Equals(parsedIntent.IntentType, "product_search", StringComparison.OrdinalIgnoreCase) ||
    string.Equals(parsedIntent.RouteFlow, ChatFlowType.ProductSearch, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            if (IsProductLookupIntent(parsedIntent))
                return false;
            if (IsDeterministicCompareIntent(parsedIntent, normalizedMessage))
                return false;
            if (IsDeterministicIntentConfident(parsedIntent))
                return false;
            if (LooksLikeSoftRecommendationRefinement(normalizedMessage) &&
    (
        existingProfile?.HasActiveRecommendationContext == true ||
        existingProfile?.LastRecommendedProducts?.Count > 0 ||
        existingProfile?.CurrentRecommendedProducts?.Count > 0 ||
        existingProfile?.BaseRecommendedProducts?.Count > 0
    ))
            {
                return false;
            }
            // Các intent thật sự chắc chắn thì không cần LLM
            if (parsedIntent.IsGreeting ||
                parsedIntent.IsOutOfScope ||
                parsedIntent.IsNoise ||
                parsedIntent.IsAck ||
                LooksLikeThanksIntent(normalizedMessage))
                return false;

            if (parsedIntent.IsOrderLookup)
                return false;

            if (parsedIntent.IsDirectProductLookup &&
                parsedIntent.MentionedProducts != null &&
                parsedIntent.MentionedProducts.Count > 0)
                return false;

            if (parsedIntent.IsDirectCompare &&
                parsedIntent.MentionedProducts != null &&
                parsedIntent.MentionedProducts.Count >= 2)
                return false;
            if (parsedIntent.ExcludedProducts != null &&
    parsedIntent.ExcludedProducts.Count > 0)
                return false;

            if (parsedIntent.ExcludedBrands != null &&
                parsedIntent.ExcludedBrands.Count > 0)
                return false;

            if (parsedIntent.ExcludedCategories != null &&
                parsedIntent.ExcludedCategories.Count > 0)
                return false;
            if (parsedIntent.IsDirectCompare &&
    string.Equals(parsedIntent.FollowUpType, "compare", StringComparison.OrdinalIgnoreCase) &&
    HasOrdinalReferenceText(normalizedMessage) &&
    parsedIntent.MentionedProducts != null &&
    parsedIntent.MentionedProducts.Count >= 1)
            {
                return false;
            }

            bool hasRecommendationContext =
                existingProfile?.HasActiveRecommendationContext == true ||
                existingProfile?.LastRecommendedProducts?.Count > 0 ||
                existingProfile?.BaseRecommendedProducts?.Count > 0;

            if (hasRecommendationContext &&
                (
                    parsedIntent.IsFollowUp ||
                    parsedIntent.IsOpenRecommendation ||
                    string.Equals(parsedIntent.IntentType, "recommend", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(parsedIntent.IntentType, "refine", StringComparison.OrdinalIgnoreCase) ||
                    !string.IsNullOrWhiteSpace(parsedIntent.Brand) ||
                    !string.IsNullOrWhiteSpace(parsedIntent.Category) ||
                    !string.IsNullOrWhiteSpace(parsedIntent.Target) ||
                    parsedIntent.PriceMin.HasValue ||
                    parsedIntent.PriceMax.HasValue ||
                    parsedIntent.TargetPrice.HasValue ||
                    parsedIntent.WantsFuelSaving ||
                    parsedIntent.WantsLargeStorage ||
                    parsedIntent.WantsEasyControl ||
                    parsedIntent.NeedsLowSeat
                ))
            {
                return true;
            }

            if (string.Equals(parsedIntent.IntentType, "unknown", StringComparison.OrdinalIgnoreCase))
                return true;

            if (IsAmbiguousContextDependentFollowUp(parsedIntent, normalizedMessage, existingProfile))
                return true;

            if (HasWeakRecommendationUnderstanding(parsedIntent))
                return true;

            if (string.Equals(parsedIntent.IntentType, "recommend", StringComparison.OrdinalIgnoreCase))
                return true;

            if (string.Equals(parsedIntent.IntentType, "refine", StringComparison.OrdinalIgnoreCase))
                return true;

            return false;
        }
        private static bool HasExclusionIntentText(string message)
        {
            var text = NormalizeText(message);

            return text.Contains("khong ") ||
                   text.Contains("ko ") ||
                   text.Contains("k ") ||
                   text.Contains("khong thich") ||
                   text.Contains("khong muon") ||
                   text.Contains("khong lay") ||
                   text.Contains("bo ") ||
                   text.Contains("loai ") ||
                   text.Contains("tru ");
        }

        private static bool LooksLikeThanksIntent(string normalizedMessage)
        {
            if (string.IsNullOrWhiteSpace(normalizedMessage))
                return false;

            var message = normalizedMessage.Trim().ToLowerInvariant();

            return message == "cảm ơn"
                || message == "cam on"
                || message == "cảm ơn nhé"
                || message == "cam on nhe"
                || message == "thanks"
                || message == "thank you"
                || message == "ok cảm ơn"
                || message == "oke cảm ơn";
        }
        private static bool HasWeakRecommendationUnderstanding(ParsedIntent parsedIntent)
        {
            return string.Equals(parsedIntent.IntentType, "recommend", StringComparison.OrdinalIgnoreCase) &&
                   string.IsNullOrWhiteSpace(parsedIntent.Target) &&
                   string.IsNullOrWhiteSpace(parsedIntent.Brand) &&
                   string.IsNullOrWhiteSpace(parsedIntent.Category) &&
                   !parsedIntent.ForWork &&
                   !parsedIntent.ForSchool &&
                   !parsedIntent.ForCity &&
                   !parsedIntent.ForTour &&
                   !parsedIntent.WantsFuelSaving &&
                   !parsedIntent.WantsLargeStorage &&
                   !parsedIntent.WantsEasyControl &&
                   !parsedIntent.NeedsLowSeat &&
                   !parsedIntent.PrefersMaleStyle &&
                   !parsedIntent.PrefersFemaleStyle &&
                   !parsedIntent.HeightCm.HasValue &&
                   !parsedIntent.PriceMin.HasValue &&
                   !parsedIntent.PriceMax.HasValue &&
                   !parsedIntent.TargetPrice.HasValue &&
                   (parsedIntent.MentionedProducts == null || parsedIntent.MentionedProducts.Count == 0);
        }
        private static bool IsAmbiguousContextDependentFollowUp(
     ParsedIntent parsedIntent,
     string normalizedMessage,
     CustomerPreferenceProfile? existingProfile)
        {
            if (existingProfile == null)
                return false;

            var message = normalizedMessage?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(message))
                return false;

            bool hasConversationContext =
                !string.IsNullOrWhiteSpace(existingProfile.LastResolvedProductName) ||
                (existingProfile.LastLookupCandidateNames?.Count > 0) ||
                existingProfile.LastResolvedOrderId.HasValue ||
                !string.IsNullOrWhiteSpace(existingProfile.LastResolvedOrderPhone) ||
                !string.IsNullOrWhiteSpace(existingProfile.PreferredBrand) ||
                !string.IsNullOrWhiteSpace(existingProfile.PreferredCategory);

            if (!hasConversationContext)
                return false;

            bool isShortMessage = message.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length <= 8;

            bool hasReferenceWords =
                message.Contains("mẫu đó") ||
                message.Contains("xe đó") ||
                message.Contains("con đó") ||
                message.Contains("con kia") ||
                message.Contains("xe kia") ||
                message.Contains("cái đó") ||
                message.Contains("cái kia") ||
                message.Contains("đơn đó") ||
                message.Contains("đơn kia") ||
                message.Contains("cái đầu") ||
                message.Contains("hôm nãy") ||
                message.Contains("lúc nãy") ||
                message.Contains("loại kia") ||
                message.Contains("bản đó");

            bool isHeuristicFollowUp =
                parsedIntent.IsFollowUp ||
                parsedIntent.HasExpandRecommendationSignal ||
                parsedIntent.HasNarrowRefinementSignal ||
                !string.IsNullOrWhiteSpace(parsedIntent.FollowUpType);

            return isShortMessage && (hasReferenceWords || isHeuristicFollowUp);
        }
       
        private async Task<ParsedIntent> EnrichIntentWithLlmAsync(
    ParsedIntent parsedIntent,
    string normalizedMessage,
    CustomerPreferenceProfile? existingProfile)
        {
            var deterministicCompareIntent = TryBuildOrdinalCompareIntent(
    normalizedMessage,
    existingProfile);

            if (deterministicCompareIntent != null)
            {
                return deterministicCompareIntent;
            }

            var llmIntent = await _llmIntentUnderstandingService.UnderstandAsync(
                            normalizedMessage,
                existingProfile);
            
            if (llmIntent == null || string.IsNullOrWhiteSpace(llmIntent.IntentType))
            {
                return parsedIntent;
            }

            bool acceptLlm =
                (string.Equals(llmIntent.IntentType, "out_of_scope", StringComparison.OrdinalIgnoreCase) && llmIntent.Confidence >= 0.65) ||
                (string.Equals(llmIntent.IntentType, "unknown", StringComparison.OrdinalIgnoreCase) && llmIntent.Confidence >= 0.60) ||
                (llmIntent.Confidence >= 0.80);

            if (!acceptLlm)
            {
                return parsedIntent;
            }

            parsedIntent.IntentType = llmIntent.IntentType;
            parsedIntent.IsFollowUp |= llmIntent.IsFollowUp;

            if (Enum.TryParse<ConversationAction>(llmIntent.Action, true, out var action))
            {
                parsedIntent.Action = action;
            }

            parsedIntent.KeepConstraints |= llmIntent.KeepConstraints;
            parsedIntent.ExcludePreviousProducts |= llmIntent.ExcludePreviousProducts;
            parsedIntent.ExcludePreviousBrands |= llmIntent.ExcludePreviousBrands;

            if (parsedIntent.Action == ConversationAction.ChangeProduct)
            {
                parsedIntent.IntentType = "refine";
                parsedIntent.IsFollowUp = true;
                parsedIntent.FollowUpType = "change_product";
                parsedIntent.HasNarrowRefinementSignal = true;
                parsedIntent.HasDeterministicProductIntent = true;
            }
        
            if (string.IsNullOrWhiteSpace(parsedIntent.FollowUpType) && !string.IsNullOrWhiteSpace(llmIntent.FollowUpType))
                parsedIntent.FollowUpType = llmIntent.FollowUpType;

            if (string.IsNullOrWhiteSpace(parsedIntent.Brand) && !string.IsNullOrWhiteSpace(llmIntent.Brand))
                parsedIntent.Brand = llmIntent.Brand;

            if (string.IsNullOrWhiteSpace(parsedIntent.Category) && !string.IsNullOrWhiteSpace(llmIntent.Category))
                parsedIntent.Category = llmIntent.Category;

            if (string.IsNullOrWhiteSpace(parsedIntent.Target) && !string.IsNullOrWhiteSpace(llmIntent.Target))
                parsedIntent.Target = llmIntent.Target;

            if (!parsedIntent.PriceMin.HasValue && llmIntent.PriceMin.HasValue)
                parsedIntent.PriceMin = llmIntent.PriceMin;

            if (!parsedIntent.PriceMax.HasValue && llmIntent.PriceMax.HasValue)
                parsedIntent.PriceMax = llmIntent.PriceMax;

            if (!parsedIntent.TargetPrice.HasValue && llmIntent.TargetPrice.HasValue)
                parsedIntent.TargetPrice = llmIntent.TargetPrice;

            if (parsedIntent.FilterType == PriceFilterType.None &&
                TryMapPriceFilterType(llmIntent.PriceFilterType, out var mappedFilterType))
            {
                parsedIntent.FilterType = mappedFilterType;
            }

            parsedIntent.ForWork |= llmIntent.ForWork;
            parsedIntent.ForSchool |= llmIntent.ForSchool;
            parsedIntent.ForCity |= llmIntent.ForCity;
            parsedIntent.ForTour |= llmIntent.ForTour;
            parsedIntent.WantsFuelSaving |= llmIntent.WantsFuelSaving;
            parsedIntent.WantsLargeStorage |= llmIntent.WantsLargeStorage;
            parsedIntent.WantsEasyControl |= llmIntent.WantsEasyControl;
            parsedIntent.NeedsLowSeat |= llmIntent.NeedsLowSeat;

            if (!parsedIntent.HeightCm.HasValue && llmIntent.HeightCm.HasValue)
                parsedIntent.HeightCm = llmIntent.HeightCm;

            if (string.IsNullOrWhiteSpace(parsedIntent.ComparisonFeature) && !string.IsNullOrWhiteSpace(llmIntent.ComparisonFeature))
                parsedIntent.ComparisonFeature = llmIntent.ComparisonFeature;

            if ((parsedIntent.MentionedProducts == null || parsedIntent.MentionedProducts.Count == 0) &&
                llmIntent.MentionedProducts != null &&
                llmIntent.MentionedProducts.Count > 0)
            {
                parsedIntent.MentionedProducts = llmIntent.MentionedProducts
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }

            if ((parsedIntent.ExcludedBrands == null || parsedIntent.ExcludedBrands.Count == 0) &&
                llmIntent.ExcludedBrands != null &&
                llmIntent.ExcludedBrands.Count > 0)
            {
                parsedIntent.ExcludedBrands = new HashSet<string>(
                    llmIntent.ExcludedBrands.Where(x => !string.IsNullOrWhiteSpace(x)),
                    StringComparer.OrdinalIgnoreCase);
            }

            if ((parsedIntent.ExcludedCategories == null || parsedIntent.ExcludedCategories.Count == 0) &&
                llmIntent.ExcludedCategories != null &&
                llmIntent.ExcludedCategories.Count > 0)
            {
                parsedIntent.ExcludedCategories = new HashSet<string>(
                    llmIntent.ExcludedCategories.Where(x => !string.IsNullOrWhiteSpace(x)),
                    StringComparer.OrdinalIgnoreCase);
            }

            if ((parsedIntent.RequestedStyles == null || parsedIntent.RequestedStyles.Count == 0) &&
                llmIntent.RequestedStyles != null &&
                llmIntent.RequestedStyles.Count > 0)
            {
                parsedIntent.RequestedStyles = new HashSet<string>(
                    llmIntent.RequestedStyles.Where(x => !string.IsNullOrWhiteSpace(x)),
                    StringComparer.OrdinalIgnoreCase);
            }

            if (!parsedIntent.IsDirectProductLookup && llmIntent.IsDirectLookup)
                parsedIntent.IsDirectProductLookup = true;

            if (!parsedIntent.IsProductSearch && string.Equals(llmIntent.IntentType, "product_search", StringComparison.OrdinalIgnoreCase))
                parsedIntent.IsProductSearch = true;

            if (!parsedIntent.IsOpenRecommendation && string.Equals(llmIntent.IntentType, "recommend", StringComparison.OrdinalIgnoreCase))
                parsedIntent.IsOpenRecommendation = true;

            if (!parsedIntent.IsDirectCompare && string.Equals(llmIntent.IntentType, "compare", StringComparison.OrdinalIgnoreCase))
                parsedIntent.IsDirectCompare = true;

            if (llmIntent.IsFollowUp)
            {
                if (string.Equals(llmIntent.FollowUpType, "expand", StringComparison.OrdinalIgnoreCase))
                    parsedIntent.HasExpandRecommendationSignal = true;

                if (string.Equals(llmIntent.FollowUpType, "refine", StringComparison.OrdinalIgnoreCase))
                    parsedIntent.HasNarrowRefinementSignal = true;
            }

            if (string.Equals(llmIntent.IntentType, "recommend", StringComparison.OrdinalIgnoreCase) && llmIntent.IsFreshSearch)
                parsedIntent.HasFreshConsultationSignal = true;

            _logger.LogInformation(
                "Merged LLM intent into parsed intent. IntentType={IntentType}, Brand={Brand}, Category={Category}, Target={Target}, Confidence={Confidence}",
                parsedIntent.IntentType,
                parsedIntent.Brand,
                parsedIntent.Category,
                parsedIntent.Target,
                llmIntent.Confidence);

            return parsedIntent;
        }
        private void ApplyPriceIntent(
    ParsedIntent parsedIntent,
    string normalizedMessage)
        {
            var priceIntent = _priceIntentParser.Parse(normalizedMessage);

            parsedIntent.PriceMin = priceIntent.MinPrice ?? parsedIntent.PriceMin;
            parsedIntent.PriceMax = priceIntent.MaxPrice ?? parsedIntent.PriceMax;
            parsedIntent.TargetPrice = priceIntent.TargetPrice ?? parsedIntent.TargetPrice;

            if (priceIntent.FilterType != PriceFilterType.None)
                parsedIntent.FilterType = priceIntent.FilterType;
        }
        private static bool TryMapPriceFilterType(
    string? priceFilterType,
    out PriceFilterType filterType)
        {
            filterType = PriceFilterType.None;

            if (string.IsNullOrWhiteSpace(priceFilterType))
                return false;

            switch (priceFilterType.Trim().ToLowerInvariant())
            {
                case "maxonly":
                case "max_only":
                case "max":
                case "under":
                case "duoi":
                case "below":
                    filterType = PriceFilterType.MaxOnly;
                    return true;

                case "minonly":
                case "min_only":
                case "min":
                case "above":
                case "tren":
                case "over":
                    filterType = PriceFilterType.MinOnly;
                    return true;

                case "range":
                case "between":
                    filterType = PriceFilterType.Range;
                    return true;

                case "around":
                case "approx":
                case "gan dung":
                    filterType = PriceFilterType.Around;
                    return true;

                default:
                    return false;
            }
        }
        private string NormalizeMessageOrThrowClarification(
    string conversationId,
    string originalMessage)
        {
            var normalizationResult = _queryNormalizationService.Analyze(originalMessage);
            var normalizedMessage = normalizationResult.NormalizedText;

            if (normalizationResult.NeedsConfirmation)
            {
                _clarificationStateService.SetPending(conversationId, normalizedMessage);

                _logger.LogInformation(
                    "Clarification required. ConversationId={ConversationId}, OriginalMessage={OriginalMessage}, NormalizedMessage={NormalizedMessage}",
                    conversationId,
                    originalMessage,
                    normalizedMessage);

                throw new ClarificationRequiredException(
                    $"Bạn muốn hỏi: \"{normalizedMessage}\" đúng không?");
            }

            return normalizedMessage;
        }
        private async Task<(CustomerPreferenceProfile MergedProfile, FlowRoutingResult BaseRouting, FlowRoutingResult FinalRouting)>
 BuildRoutingAsync(
     string conversationId,
     string normalizedMessage,
     ParsedIntent effectiveIntent,
     RecommendationContextDecision contextDecision,
     bool isFreshRecommendationByCurrentMessage)
        {
           var isRestartRecommendation =
    string.Equals(
        effectiveIntent.FollowUpType,
        "restart_recommendation",
        StringComparison.OrdinalIgnoreCase);

if (isRestartRecommendation)
{
    await _conversationPreferenceService.ResetForFreshConsultationAsync(conversationId);

    effectiveIntent.IntentType = "recommend";
    effectiveIntent.RouteFlow = ChatFlowType.Recommendation;
    effectiveIntent.IsFollowUp = false;
    effectiveIntent.IsDirectCompare = false;
    effectiveIntent.IsOpenRecommendation = true;
    effectiveIntent.HasFreshConsultationSignal = true;

    effectiveIntent.KeepConstraints = false;
    effectiveIntent.ExcludePreviousProducts = false;
    effectiveIntent.ExcludePreviousBrands = false;

    effectiveIntent.Brand = null;
    effectiveIntent.Category = null;
    effectiveIntent.Target = null;

    effectiveIntent.PriceMin = null;
    effectiveIntent.PriceMax = null;
    effectiveIntent.TargetPrice = null;
    effectiveIntent.FilterType = PriceFilterType.None;

    effectiveIntent.ExcludedBrands.Clear();
    effectiveIntent.ExcludedProducts.Clear();
    effectiveIntent.ExcludedCategories.Clear();

    effectiveIntent.ForWork = false;
    effectiveIntent.ForSchool = false;
    effectiveIntent.ForCity = false;
    effectiveIntent.ForTour = false;

    effectiveIntent.WantsFuelSaving = false;
    effectiveIntent.WantsLargeStorage = false;
    effectiveIntent.WantsEasyControl = false;
    effectiveIntent.NeedsLowSeat = false;

    effectiveIntent.PrefersMaleStyle = false;
    effectiveIntent.PrefersFemaleStyle = false;

    effectiveIntent.RequestedStyles.Clear();
}

var isFreshRecommendation =
    contextDecision == RecommendationContextDecision.New ||
    isFreshRecommendationByCurrentMessage ||
    isRestartRecommendation;
            bool isRankingFollowUp =
                string.Equals(effectiveIntent.FollowUpType, "rank_current_list", StringComparison.OrdinalIgnoreCase) ||
                effectiveIntent.IsProductRankingQuery ||
                LooksLikeRankingFromCurrentRecommendationList(normalizedMessage);
            var intentForMerge = isRankingFollowUp
    ? effectiveIntent.Clone()
    : effectiveIntent;

            if (isRankingFollowUp)
            {
                intentForMerge.WantsFuelSaving = false;
                intentForMerge.WantsLargeStorage = false;
                intentForMerge.WantsEasyControl = false;
                intentForMerge.NeedsLowSeat = false;
                intentForMerge.ForWork = false;
                intentForMerge.ForSchool = false;
                intentForMerge.ForCity = false;
                intentForMerge.ForTour = false;
                intentForMerge.HasNarrowRefinementSignal = false;
                intentForMerge.HasExpandRecommendationSignal = false;
            }

            var mergedProfile = await _conversationPreferenceService.MergeAsync(
                conversationId,
                intentForMerge,
                isFreshRecommendation
            ) ?? new CustomerPreferenceProfile();

            if (effectiveIntent.PriceMin.HasValue)
                mergedProfile.PriceMin = effectiveIntent.PriceMin;

            if (effectiveIntent.PriceMax.HasValue)
                mergedProfile.PriceMax = effectiveIntent.PriceMax;

            if (effectiveIntent.TargetPrice.HasValue)
                mergedProfile.TargetPrice = effectiveIntent.TargetPrice;

            var baseRouting = _chatFlowRouter.Route(
                normalizedMessage,
                effectiveIntent,
                mergedProfile);

            var finalRouting = _flowDecisionService.ResolveFinalRouting(
                normalizedMessage,
                effectiveIntent,
                mergedProfile,
                contextDecision,
                baseRouting);

            mergedProfile.ActiveFlow = finalRouting.FlowType;
            mergedProfile.UpdatedAtUtc = DateTime.UtcNow;

            _logger.LogInformation(
                "Profile flow updated. ConversationId={ConversationId}, ActiveFlow={ActiveFlow}",
                conversationId,
                mergedProfile.ActiveFlow);

            return (mergedProfile, baseRouting, finalRouting);
        }
        private void LogContextSummary(
      string conversationId,
      ParsedIntent parsedIntent,
      ParsedIntent effectiveIntent,
      TurnContextBuildResult turnContext,
      FlowRoutingResult finalRouting,
      CustomerPreferenceProfile mergedProfile)
        {
            _logger.LogInformation(
                "ConversationId={ConversationId} | ParsedIntent: IntentType={IntentType}, Brand={Brand}, Category={Category}, Target={Target}, PriceMin={PriceMin}, PriceMax={PriceMax}, TargetPrice={TargetPrice}, FilterType={FilterType} | EffectiveIntent: Brand={EffectiveBrand}, Category={EffectiveCategory}, Target={EffectiveTarget}, PriceMin={EffectivePriceMin}, PriceMax={EffectivePriceMax}, TargetPrice={EffectiveTargetPrice}, FilterType={EffectiveFilterType} | GoalContinuity={GoalContinuity} | IsFollowUp={IsFollowUp} | IsGoalSwitch={IsGoalSwitch} | Reason={Reason} | FinalFlow={FinalFlow}",
                conversationId,
                parsedIntent.IntentType,
                parsedIntent.Brand,
                parsedIntent.Category,
                parsedIntent.Target,
                parsedIntent.PriceMin,
                parsedIntent.PriceMax,
                parsedIntent.TargetPrice,
                parsedIntent.FilterType,
                effectiveIntent.Brand,
                effectiveIntent.Category,
                effectiveIntent.Target,
                effectiveIntent.PriceMin,
                effectiveIntent.PriceMax,
                effectiveIntent.TargetPrice,
                effectiveIntent.FilterType,
               turnContext.GoalContinuity,
turnContext.IsFollowUp,
turnContext.IsGoalSwitch,
turnContext.Reason,
                finalRouting.FlowType);

            _logger.LogInformation(
                "Profile snapshot. ConversationId={ConversationId}, Target={Target}, PreferredBrand={PreferredBrand}, PreferredCategory={PreferredCategory}, PriceMin={PriceMin}, PriceMax={PriceMax}, TargetPrice={TargetPrice}, ForWork={ForWork}, ForSchool={ForSchool}, WantsFuelSaving={WantsFuelSaving}, WantsLargeStorage={WantsLargeStorage}, NeedsLowSeat={NeedsLowSeat}, ActiveFlow={ActiveFlow}",
                conversationId,
                mergedProfile.Target,
                mergedProfile.PreferredBrand,
                mergedProfile.PreferredCategory,
                mergedProfile.PriceMin,
                mergedProfile.PriceMax,
                mergedProfile.TargetPrice,
                mergedProfile.ForWork,
                mergedProfile.ForSchool,
                mergedProfile.WantsFuelSaving,
                mergedProfile.WantsLargeStorage,
                mergedProfile.NeedsLowSeat,
                mergedProfile.ActiveFlow);
        }
        private void HydrateProfileFromState(
    CustomerPreferenceProfile profile,
    ConversationState? state)
        {
            if (profile == null || state == null)
                return;
            var constraints = state.Constraints ?? new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            // Nếu profile trong RAM đã có context tốt rồi thì ưu tiên giữ nguyên.
            bool hasLiveRecommendationContext =
                profile.HasActiveRecommendationContext &&
                profile.LastRecommendedProducts != null &&
                profile.LastRecommendedProducts.Count > 0;

            bool hasLiveLookupContext =
                !string.IsNullOrWhiteSpace(profile.LastLookupProductName) ||
                profile.LastLookupProductId.HasValue;

            bool hasLiveCompareContext =
                profile.HasActiveCompareContext &&
                profile.LastComparedProducts != null &&
                profile.LastComparedProducts.Count >= 2;

            if (hasLiveRecommendationContext || hasLiveLookupContext || hasLiveCompareContext)
                return;

            profile.ActiveFlow ??= state.CurrentGoalType;
            profile.LastIntentType ??= state.LastIntentType;
            profile.UpdatedAtUtc = state.UpdatedAtUtc;

            if (constraints.TryGetValue("brand", out var brand) &&
                !string.IsNullOrWhiteSpace(brand) &&
                string.IsNullOrWhiteSpace(profile.PreferredBrand))
            {
                profile.PreferredBrand = brand;
            }

            if (constraints.TryGetValue("category", out var category) &&
                !string.IsNullOrWhiteSpace(category) &&
                string.IsNullOrWhiteSpace(profile.PreferredCategory))
            {
                profile.PreferredCategory = category;
            }

            if (constraints.TryGetValue("target", out var target) &&
                !string.IsNullOrWhiteSpace(target) &&
                string.IsNullOrWhiteSpace(profile.Target))
            {
                profile.Target = target;
            }

            if (constraints.TryGetValue("priceMin", out var priceMinText) &&
                decimal.TryParse(priceMinText, out var priceMin) &&
                !profile.PriceMin.HasValue)
            {
                profile.PriceMin = priceMin;
            }

            if (constraints.TryGetValue("priceMax", out var priceMaxText) &&
                decimal.TryParse(priceMaxText, out var priceMax) &&
                !profile.PriceMax.HasValue)
            {
                profile.PriceMax = priceMax;
            }

            if (constraints.TryGetValue("targetPrice", out var targetPriceText) &&
                decimal.TryParse(targetPriceText, out var targetPrice) &&
                !profile.TargetPrice.HasValue)
            {
                profile.TargetPrice = targetPrice;
            }

            if (constraints.TryGetValue("filterType", out var filterTypeText) &&
                Enum.TryParse<PriceFilterType>(filterTypeText, true, out var filterType) &&
                profile.FilterType == PriceFilterType.None)
            {
                profile.FilterType = filterType;
            }

            if (constraints.TryGetValue("forWork", out var forWorkText) &&
                bool.TryParse(forWorkText, out var forWork) &&
                !profile.ForWork)
            {
                profile.ForWork = forWork;
            }

            if (constraints.TryGetValue("forSchool", out var forSchoolText) &&
                bool.TryParse(forSchoolText, out var forSchool) &&
                !profile.ForSchool)
            {
                profile.ForSchool = forSchool;
            }

            if (constraints.TryGetValue("forCity", out var forCityText) &&
                bool.TryParse(forCityText, out var forCity) &&
                !profile.ForCity)
            {
                profile.ForCity = forCity;
            }
                
            if (constraints.TryGetValue("forTour", out var forTourText) &&
                bool.TryParse(forTourText, out var forTour) &&
                !profile.ForTour)
            {
                profile.ForTour = forTour;
            }

            if (constraints.TryGetValue("wantsFuelSaving", out var fuelText) &&
                bool.TryParse(fuelText, out var fuelSaving) &&
                !profile.WantsFuelSaving)
            {
                profile.WantsFuelSaving = fuelSaving;
            }

            if (constraints.TryGetValue("wantsLargeStorage", out var storageText) &&
                bool.TryParse(storageText, out var largeStorage) &&
                !profile.WantsLargeStorage)
            {
                profile.WantsLargeStorage = largeStorage;
            }

            if (constraints.TryGetValue("wantsEasyControl", out var easyText) &&
                bool.TryParse(easyText, out var easyControl) &&
                !profile.WantsEasyControl)
            {
                profile.WantsEasyControl = easyControl;
            }

            if (constraints.TryGetValue("needsLowSeat", out var lowSeatText) &&
                bool.TryParse(lowSeatText, out var needsLowSeat) &&
                !profile.NeedsLowSeat)
            {
                profile.NeedsLowSeat = needsLowSeat;
            }
                    
            if (constraints.TryGetValue("prefersMaleStyle", out var maleText) &&
                bool.TryParse(maleText, out var prefersMale) &&
                !profile.PrefersMaleStyle)
            {
                profile.PrefersMaleStyle = prefersMale;
            }

            if (constraints.TryGetValue("prefersFemaleStyle", out var femaleText) &&
                bool.TryParse(femaleText, out var prefersFemale) &&
                !profile.PrefersFemaleStyle)
            {
                profile.PrefersFemaleStyle = prefersFemale;
            }

            if (state.MentionedProductNames != null && state.MentionedProductNames.Count > 0)
            {
                profile.LastMentionedProducts = state.MentionedProductNames
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }

            if (string.Equals(state.CurrentGoalType, ChatFlowType.Recommendation, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(state.CurrentGoalType, ChatFlowType.Refinement, StringComparison.OrdinalIgnoreCase))
            {
                if (state.MentionedProductNames != null && state.MentionedProductNames.Count > 0)
                {
                    profile.LastRecommendedProducts = state.MentionedProductNames
                        .Where(x => !string.IsNullOrWhiteSpace(x))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();
                }

                if (state.MentionedProductIds != null && state.MentionedProductIds.Count > 0)
                {
                    profile.LastRecommendedProductIds = state.MentionedProductIds
                        .Distinct()
                        .ToList();
                }

                profile.HasActiveRecommendationContext =
                    profile.LastRecommendedProducts != null &&
                    profile.LastRecommendedProducts.Count > 0;
            }

            if (string.Equals(state.CurrentGoalType, ChatFlowType.Compare, StringComparison.OrdinalIgnoreCase))
            {
                profile.LastComparedProducts = state.MentionedProductNames?
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Take(2)
                    .ToList() ?? new List<string>();

                profile.HasActiveCompareContext = profile.LastComparedProducts.Count >= 2;
            }

            if (string.Equals(state.CurrentGoalType, ChatFlowType.ProductLookup, StringComparison.OrdinalIgnoreCase))
            {
                profile.LastLookupProductName = state.LastResolvedReference;

                if (state.MentionedProductIds != null && state.MentionedProductIds.Count > 0)
                {
                    profile.LastLookupProductId = state.MentionedProductIds.First();
                }
            }
        }

        private async Task PersistConversationStateAsync(
     ChatOrchestrationContext context,
     ChatResponse response)
        {
            if (context == null)
                return;

            var profile = await _conversationPreferenceService.GetAsync(context.ConversationId);
            var safeProfile = profile ?? new CustomerPreferenceProfile();

            var patch = BuildStatePatch(context, response, safeProfile);
            await _conversationStateService.ApplyPatchAsync(
                context.ConversationId,
                patch,
                context.Request?.Channel,
                context.Request?.UserId);
        }
        private ConversationStatePatch BuildStatePatch(
            ChatOrchestrationContext context,
            ChatResponse response,
            CustomerPreferenceProfile profile)
        {
            var constraints = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                ["brand"] = profile.PreferredBrand,
                ["category"] = profile.PreferredCategory,
                ["target"] = profile.Target,
                ["priceMin"] = profile.PriceMin?.ToString(),
                ["priceMax"] = profile.PriceMax?.ToString(),
                ["targetPrice"] = profile.TargetPrice?.ToString(),
                ["filterType"] = profile.FilterType.ToString(),
                ["forWork"] = profile.ForWork.ToString(),
                ["forSchool"] = profile.ForSchool.ToString(),
                ["forCity"] = profile.ForCity.ToString(),
                ["forTour"] = profile.ForTour.ToString(),
                ["wantsFuelSaving"] = profile.WantsFuelSaving.ToString(),
                ["wantsLargeStorage"] = profile.WantsLargeStorage.ToString(),
                ["wantsEasyControl"] = profile.WantsEasyControl.ToString(),
                ["needsLowSeat"] = profile.NeedsLowSeat.ToString(),
                ["prefersMaleStyle"] = profile.PrefersMaleStyle.ToString(),
                ["prefersFemaleStyle"] = profile.PrefersFemaleStyle.ToString()
            };

            var mentionedProductIds = new List<int>();
            var mentionedProductNames = new List<string>();
            var currentGoalType = NormalizeGoalType(context.FinalRouting?.FlowType, profile);
            bool isRecommendationFollowUp =
    string.Equals(context.FinalRouting?.FlowType, ChatFlowType.RecommendationFollowUp, StringComparison.OrdinalIgnoreCase);
            if (isRecommendationFollowUp &&
     profile.LastRecommendedProducts != null &&
     profile.LastRecommendedProducts.Count > 0)
            {
                mentionedProductNames = profile.LastRecommendedProducts
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                if (profile.LastRecommendedProductIds != null && profile.LastRecommendedProductIds.Count > 0)
                {
                    mentionedProductIds = profile.LastRecommendedProductIds
                        .Distinct()
                        .ToList();
                }
            }
            else if (response?.Products != null && response.Products.Count > 0)
            {
            if (profile.LastRecommendedProductIds != null && profile.LastRecommendedProductIds.Count > 0)
                    mentionedProductIds = profile.LastRecommendedProductIds.Distinct().ToList();
                else if (profile.LastSearchProductIds != null && profile.LastSearchProductIds.Count > 0)
                    mentionedProductIds = profile.LastSearchProductIds.Distinct().ToList();
                if (string.Equals(currentGoalType, ChatFlowType.Compare, StringComparison.OrdinalIgnoreCase) &&
                    profile.LastComparedProducts != null &&
                    profile.LastComparedProducts.Count > 0)
                {
                    mentionedProductNames = profile.LastComparedProducts
                        .Where(x => !string.IsNullOrWhiteSpace(x))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();
                }
                else if (profile.LastRecommendedProducts != null && profile.LastRecommendedProducts.Count > 0)
                {
                    mentionedProductNames = profile.LastRecommendedProducts
                        .Where(x => !string.IsNullOrWhiteSpace(x))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();
                }
                else if (profile.LastMentionedProducts != null && profile.LastMentionedProducts.Count > 0)
                {
                    mentionedProductNames = profile.LastMentionedProducts
                        .Where(x => !string.IsNullOrWhiteSpace(x))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();
                }
                else if (profile.LastComparedProducts != null && profile.LastComparedProducts.Count > 0)
                {
                    mentionedProductNames = profile.LastComparedProducts
                        .Where(x => !string.IsNullOrWhiteSpace(x))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();
                }
            }
            if (string.Equals(currentGoalType, ChatFlowType.Compare, StringComparison.OrdinalIgnoreCase) &&
    mentionedProductNames.Count >= 2)
            {
                profile.HasActiveCompareContext = true;
                profile.LastComparedProducts = mentionedProductNames
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Take(2)
                    .ToList();

                profile.ActiveFlow = ChatFlowType.Compare;
            }
            var isAwaitingClarification = LooksLikeClarificationResponse(response?.Reply);
            var currentGoalStatus = isAwaitingClarification ? "pending_clarification" : "active";

            return new ConversationStatePatch
            {
                CurrentDomain = ResolveCurrentDomain(context.EffectiveIntent, currentGoalType),
                CurrentGoalType = currentGoalType,
                CurrentGoalStatus = currentGoalStatus,
                LastIntentType = context.EffectiveIntent?.IntentType,
                LastQuestionType = ResolveLastQuestionType(context.EffectiveIntent, currentGoalType),
                LastBotQuestionType = ResolveLastBotQuestionType(response),
                LastResolvedReference = ResolveLastResolvedReference(profile, mentionedProductNames),
                Constraints = constraints,
                CandidateProductIds = mentionedProductIds,
                MentionedProductIds = mentionedProductIds,
                MentionedProductNames = mentionedProductNames,
                TurnSummary = BuildTurnSummary(context, response, currentGoalType, mentionedProductNames),
                CarryForwardConfidence = ResolveCarryForwardConfidence(context, profile),
                IsAwaitingClarification = isAwaitingClarification
            };
        }

        private static string ResolveCurrentDomain(ParsedIntent? intent, string? currentGoalType)
        {
            if (string.Equals(currentGoalType, ChatFlowType.OrderLookup, StringComparison.OrdinalIgnoreCase))
                return "don_hang";

            if (intent?.IsOutOfScope == true)
                return "out_of_scope";

            return "xe_may";
        }

        private static string ResolveLastQuestionType(ParsedIntent? intent, string? currentGoalType)
        {
            if (intent == null)
                return currentGoalType ?? "unknown";

            if (string.Equals(currentGoalType, ChatFlowType.ProductLookup, StringComparison.OrdinalIgnoreCase))
                return string.IsNullOrWhiteSpace(intent.LookupField) ? "product_lookup" : $"lookup_{intent.LookupField}";

            if (string.Equals(currentGoalType, ChatFlowType.Compare, StringComparison.OrdinalIgnoreCase))
                return string.IsNullOrWhiteSpace(intent.ComparisonFeature) ? "compare" : $"compare_{intent.ComparisonFeature}";

            if (string.Equals(currentGoalType, ChatFlowType.Refinement, StringComparison.OrdinalIgnoreCase))
                return "refinement";

            if (string.Equals(currentGoalType, ChatFlowType.ProductSearch, StringComparison.OrdinalIgnoreCase))
                return "product_search";

            if (string.Equals(currentGoalType, ChatFlowType.Recommendation, StringComparison.OrdinalIgnoreCase))
                return "recommendation";

            return intent.IntentType ?? "unknown";
        }

        private static string? ResolveLastBotQuestionType(ChatResponse? response)
        {
            if (response == null || string.IsNullOrWhiteSpace(response.Reply))
                return null;

            var reply = response.Reply.Trim().ToLowerInvariant();

            if (reply.Contains("nói rõ hơn"))
                return "clarify_more";

            if (reply.Contains("hãng"))
                return "clarify_brand";

            if (reply.Contains("mức giá") || reply.Contains("ngân sách"))
                return "clarify_budget";

            if (reply.Contains("nhu cầu"))
                return "clarify_use_case";

            return null;
        }

        private static string? ResolveLastResolvedReference(
            CustomerPreferenceProfile profile,
            List<string> mentionedProductNames)
        {
            if (!string.IsNullOrWhiteSpace(profile.LastLookupProductName))
                return profile.LastLookupProductName;

            if (mentionedProductNames.Count > 0)
                return mentionedProductNames.First();

            if (profile.LastMentionedProducts != null && profile.LastMentionedProducts.Count > 0)
                return profile.LastMentionedProducts.First();

            return null;
        }

        private static string BuildTurnSummary(
            ChatOrchestrationContext context,
            ChatResponse? response,
            string? currentGoalType,
            List<string> mentionedProductNames)
        {
            var productText = mentionedProductNames.Count > 0
                ? string.Join(", ", mentionedProductNames.Take(3))
                : "không có sản phẩm cụ thể";

            return $"Flow={currentGoalType ?? "unknown"}; Intent={context.EffectiveIntent?.IntentType ?? "unknown"}; Products={productText}; ReplyOk={(response?.Success == true)}";
        }

        private static decimal ResolveCarryForwardConfidence(
            ChatOrchestrationContext context,
            CustomerPreferenceProfile profile)
        {
            if (string.Equals(context.FinalRouting?.FlowType, ChatFlowType.Refinement, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(context.FinalRouting?.FlowType, ChatFlowType.Compare, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(context.FinalRouting?.FlowType, ChatFlowType.ProductLookup, StringComparison.OrdinalIgnoreCase))
            {
                return 0.95m;
            }

            if (profile.HasActiveRecommendationContext &&
                profile.LastRecommendedProducts != null &&
                profile.LastRecommendedProducts.Count > 0)
            {
                return 0.85m;
            }

            return 0.60m;
        }

        private static bool LooksLikeClarificationResponse(string? reply)
        {
            if (string.IsNullOrWhiteSpace(reply))
                return false;

            var text = reply.Trim().ToLowerInvariant();

            return text.Contains("bạn thử nói rõ hơn")
        || text.Contains("bạn cứ nói thêm")
        || text.Contains("cho mình biết thêm")
        || text.Contains("hãy nói rõ")
        || text.Contains("tư vấn lại")
        || text.Contains("so sánh tiếp")
        || text.Contains("mình cần thêm")
        || text.Contains("nới rộng tiêu chí")
        || text.Contains("giữ danh sách trên")
        || text.Contains("bạn muốn mình xử lý theo hướng nào");
        }

        private static string? NormalizeGoalType(string? flowType, CustomerPreferenceProfile profile)
        {
            if (!string.IsNullOrWhiteSpace(flowType) &&
                !string.Equals(flowType, ChatFlowType.Unknown, StringComparison.OrdinalIgnoreCase))
            {
                return flowType;
            }

            if (!string.IsNullOrWhiteSpace(profile.ActiveFlow))
                return profile.ActiveFlow;

            if (profile.HasActiveCompareContext)
                return ChatFlowType.Compare;

            if (!string.IsNullOrWhiteSpace(profile.LastLookupProductName))
                return ChatFlowType.ProductLookup;

            if (profile.HasActiveRecommendationContext)
                return ChatFlowType.Recommendation;

            return ChatFlowType.Unknown;
        }
        private static RecommendationContextDecision MapTurnContextToRecommendationDecision(
     TurnContextBuildResult? turnContext,
     ParsedIntent? effectiveIntent)
        {
            if (turnContext == null || effectiveIntent == null)
                return RecommendationContextDecision.None;

            if (effectiveIntent.IsOutOfScope ||
                effectiveIntent.IsNoise ||
                effectiveIntent.IsAck ||
                effectiveIntent.IsGreeting)
            {
                return RecommendationContextDecision.None;
            }

            bool hasDomainSignal =
    effectiveIntent.IsDirectProductLookup ||
    effectiveIntent.IsProductSearch ||
    effectiveIntent.IsOpenRecommendation ||
    effectiveIntent.IsDirectCompare ||
    effectiveIntent.IsOrderLookup ||
    !string.IsNullOrWhiteSpace(effectiveIntent.Brand) ||
    !string.IsNullOrWhiteSpace(effectiveIntent.Category) ||
    !string.IsNullOrWhiteSpace(effectiveIntent.Target) ||
    effectiveIntent.PriceMin.HasValue ||
    effectiveIntent.PriceMax.HasValue ||
    effectiveIntent.TargetPrice.HasValue ||
    (effectiveIntent.MentionedProducts?.Count > 0) ||
    (effectiveIntent.ExcludedProducts?.Count > 0) ||
    (effectiveIntent.ExcludedBrands?.Count > 0) ||
    (effectiveIntent.ExcludedCategories?.Count > 0);

            if (string.Equals(turnContext.GoalContinuity, "new_goal", StringComparison.OrdinalIgnoreCase)
    && hasDomainSignal
    && !IsStrongStandaloneIntent(effectiveIntent))
            {
                return RecommendationContextDecision.New;
            }

            return RecommendationContextDecision.None;
        }


        private static void PreserveDeterministicExclusions(
     ParsedIntent parsedIntent,
     ParsedIntent effectiveIntent)
        {
            if (parsedIntent == null || effectiveIntent == null)
                return;

            bool hasParsedExclusion =
                parsedIntent.ExcludedProducts.Any() ||
                parsedIntent.ExcludedBrands.Any() ||
                parsedIntent.ExcludedCategories.Any();

            if (!hasParsedExclusion)
                return;

            foreach (var item in parsedIntent.ExcludedProducts)
                effectiveIntent.ExcludedProducts.Add(item);

            foreach (var item in parsedIntent.ExcludedBrands)
                effectiveIntent.ExcludedBrands.Add(item);

            foreach (var item in parsedIntent.ExcludedCategories)
                effectiveIntent.ExcludedCategories.Add(item);

            effectiveIntent.IsOutOfScope = false;
            effectiveIntent.IsNoise = false;
            effectiveIntent.IsAck = false;

            if (string.Equals(effectiveIntent.IntentType, "compare", StringComparison.OrdinalIgnoreCase) ||
     effectiveIntent.IsDirectCompare ||
     string.Equals(effectiveIntent.RouteFlow, ChatFlowType.Compare, StringComparison.OrdinalIgnoreCase))
            {
                effectiveIntent.IntentType = "refine";
                effectiveIntent.IsDirectCompare = false;
                effectiveIntent.RouteFlow = null;
                effectiveIntent.IsFollowUp = true;
                effectiveIntent.FollowUpType ??= "exclude";
                effectiveIntent.HasNarrowRefinementSignal = true;
                effectiveIntent.HasDeterministicProductIntent = true;
                return;
            }

            bool looksLikeFreshRecommendation =
                string.Equals(effectiveIntent.IntentType, "recommend", StringComparison.OrdinalIgnoreCase) ||
                effectiveIntent.IsOpenRecommendation ||
                effectiveIntent.HasFreshConsultationSignal ||
                !string.IsNullOrWhiteSpace(effectiveIntent.Brand) ||
                !string.IsNullOrWhiteSpace(effectiveIntent.Category) ||
                !string.IsNullOrWhiteSpace(effectiveIntent.Target) ||
                effectiveIntent.PriceMin.HasValue ||
                effectiveIntent.PriceMax.HasValue ||
                effectiveIntent.TargetPrice.HasValue ||
                effectiveIntent.ForWork ||
                effectiveIntent.ForSchool ||
                effectiveIntent.ForCity ||
                effectiveIntent.ForTour ||
                effectiveIntent.PrefersMaleStyle ||
                effectiveIntent.PrefersFemaleStyle;

            if (!looksLikeFreshRecommendation)
            {
                effectiveIntent.IntentType = "refine";
                effectiveIntent.IsFollowUp = true;
                effectiveIntent.FollowUpType ??= "exclude";
                effectiveIntent.HasDeterministicProductIntent = true;
            }
        }
        private static void ClearCompareContextIfNeeded(CustomerPreferenceProfile profile)
        {
            if (profile == null || !profile.HasActiveCompareContext)
                return;

            profile.HasActiveCompareContext = false;
            profile.LastComparedProducts?.Clear();
            profile.LastComparisonFeature = null;
            profile.ActiveFlow = ChatFlowType.Recommendation;
        }
        private static FlowRoutingResult ForceExitCompareContextForRecommendationFollowUp(
    string normalizedMessage,
    ParsedIntent effectiveIntent,
    CustomerPreferenceProfile profile,
    FlowRoutingResult finalRouting)
        {
            if (finalRouting == null)
                return new FlowRoutingResult();

            if (profile == null)
                return finalRouting;

            if (!profile.HasActiveRecommendationContext || !profile.HasActiveCompareContext)
                return finalRouting;

            var text = NormalizeText(normalizedMessage);

            bool hasExplicitCompare =
                text.Contains("so sanh") ||
                text.Contains("so voi") ||
                text.Contains("khac nhau") ||
                LooksLikeCompareCriterionFollowUp(text, profile) ||
                (
                    effectiveIntent.MentionedProducts != null &&
                    effectiveIntent.MentionedProducts.Count >= 2
                );

            if (hasExplicitCompare)
                return finalRouting;

            bool looksLikeRecommendationFollowUp =
                text.Contains("cop rong") ||
                text.Contains("tiet kiem xang") ||
                text.Contains("de chong chan") ||
                text.Contains("mau khac") ||
                text.Contains("xe khac") ||
                text.Contains("khac di") ||
                text.Contains("xe nao on") ||
                text.Contains("mau nao on") ||
                text.Contains("chon xe nao") ||
                text.Contains("honda di") ||
                text.Contains("yamaha di") ||
                text.Contains("suzuki di") ||
                text.Contains("sym di") ||
                text.Contains("piaggio di") ||
                !string.IsNullOrWhiteSpace(effectiveIntent.Brand);

            if (!looksLikeRecommendationFollowUp)
                return finalRouting;

            ClearCompareContextIfNeeded(profile);

            effectiveIntent.IsDirectCompare = false;
            effectiveIntent.IsFollowUp = true;

            if (text.Contains("mau khac") || text.Contains("xe khac") || text.Contains("khac di"))
                effectiveIntent.ComparisonFeature = "alternative";

            if (text.Contains("xe nao on") || text.Contains("mau nao on") || text.Contains("chon xe nao"))
                effectiveIntent.ComparisonFeature = "decide_best";

            if (text.Contains("cop rong"))
            {
                effectiveIntent.WantsLargeStorage = true;
                effectiveIntent.ComparisonFeature = "storage";
            }

            return new FlowRoutingResult
            {
                FlowType = ChatFlowType.Refinement,
                Reason = "force_exit_compare_context_for_recommendation_followup",
                ShouldUseAiFallback = false
            };
        }
        private static bool LooksLikeCompareCriterionFollowUp(string normalizedText, CustomerPreferenceProfile profile)
        {
            if (profile == null ||
                !profile.HasActiveCompareContext ||
                profile.LastComparedProducts == null ||
                profile.LastComparedProducts.Count < 2)
            {
                return false;
            }

            var text = NormalizeText(normalizedText);

            return text.Contains("tiet kiem xang") ||
                   text.Contains("hao xang") ||
                   text.Contains("cop rong") ||
                   text.Contains("de chong chan") ||
                   text.Contains("de di") ||
                   text.Contains("di lam") ||
                   text.Contains("di hoc") ||
                   text.Contains("chon xe nao") ||
                   text.Contains("nen chon") ||
                   text.Contains("xe nao") ||
                   text.Contains("mau nao") ||
                   text.Contains("tot hon") ||
                   text.Contains("on hon") ||
                   text.Contains("hop hon");
        }
        private static bool LooksLikeSoftPreferenceRefinement(string message)
        {
            var text = NormalizeText(message);

            return text.Contains("dep hon") ||
                   text.Contains("xe dep hon") ||
                   text.Contains("dep chut") ||
                   text.Contains("thoi trang hon") ||
                   text.Contains("nu tinh hon") ||
                   text.Contains("nam tinh hon") ||
                   text.Contains("manh hon") ||
                   text.Contains("khoe hon") ||
                   text.Contains("may khoe hon") ||
                   text.Contains("may khoe") ||
                   text.Contains("boc hon") ||
                   text.Contains("em hon") ||
                   text.Contains("may em hon") ||
                   text.Contains("tiet kiem hon") ||
                   text.Contains("tiet kiem xang hon") ||
                   text.Contains("it hao xang hon") ||
                   text.Contains("cop rong hon") ||
                   text.Contains("de di hon") ||
                   text.Contains("de lai hon") ||
                   text.Contains("de chong chan hon") ||
                   text.Contains("cao cap hon") ||
                   text.Contains("xin hon") ||
                   text.Contains("ngau hon");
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

        private static string? ExtractUnknownCompareTarget(string? message, string? knownProduct)
        {
            var text = NormalizeText(message);
            if (string.IsNullOrWhiteSpace(text))
                return null;

            var match = Regex.Match(
                text,
                @"\b(?:voi|va)\s+(?:xe\s+|mau\s+|con\s+)?(?<target>[a-z0-9][a-z0-9\s]{1,40})$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

            if (!match.Success)
                return null;

            var candidate = Regex.Replace(
                match.Groups["target"].Value,
                @"\b(gia|bao nhieu|con hang|khong|thi sao)\b",
                " ",
                RegexOptions.IgnoreCase);

            candidate = Regex.Replace(candidate, @"\s+", " ").Trim();
            if (string.IsNullOrWhiteSpace(candidate))
                return null;

            var normalizedKnown = NormalizeText(knownProduct);
            if (!string.IsNullOrWhiteSpace(normalizedKnown) &&
                (normalizedKnown.Contains(candidate, StringComparison.OrdinalIgnoreCase) ||
                 candidate.Contains(normalizedKnown, StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }

            return candidate;
        }
      
        private static bool IsFreshRecommendationRequest(string message, ParsedIntent intent)
        {
            if (intent == null)
                return false;

            var text = NormalizeText(message);

            bool hasFreshPhrase =
                text.Contains("tu van") ||
                text.Contains("goi y") ||
                text.Contains("nen mua") ||
                text.Contains("chon xe") ||
                text.Contains("tim xe");

            bool hasNewNeed =
    !string.IsNullOrWhiteSpace(intent.Target) ||
    intent.TargetPrice.HasValue ||
    intent.PriceMin.HasValue ||
    intent.PriceMax.HasValue ||
    !string.IsNullOrWhiteSpace(intent.Category) ||
    !string.IsNullOrWhiteSpace(intent.Brand) ||
    intent.PrefersMaleStyle ||
    intent.PrefersFemaleStyle ||
    intent.ForWork ||
    intent.ForSchool ||
    intent.ForCity ||
    intent.ForTour ||
    intent.WantsFuelSaving ||
    intent.WantsLargeStorage ||
    intent.WantsEasyControl ||
    intent.NeedsLowSeat ||
    !string.IsNullOrWhiteSpace(intent.ComparisonFeature) ||
    (intent.RequestedStyles != null && intent.RequestedStyles.Count > 0);
            bool textHasNewNeed =
    text.Contains("xe so") ||
    text.Contains("xe ga") ||
    text.Contains("con tay") ||
    text.Contains("ben") ||
    text.Contains("bền") ||
    text.Contains("tiet kiem xang") ||
    text.Contains("cop rong") ||
    text.Contains("di lam") ||
    text.Contains("di hoc") ||
    text.Contains("de chong chan") ||
    text.Contains("de di");

            return hasFreshPhrase && (hasNewNeed || textHasNewNeed);
        }
        private static bool MessageHasExplicitPrice(string message)
        {
            var text = NormalizeText(message);

            return text.Contains("trieu") ||
                   text.Contains("k") ||
                   text.Contains("vnd") ||
                   text.Contains("vnđ") ||
                   text.Any(char.IsDigit);
        }
        private static bool IsDeterministicCompareIntent(ParsedIntent? intent, string? message)
        {
            if (intent == null)
                return false;

            var mentionedCount = intent.MentionedProducts?
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count() ?? 0;

            if (intent.IsDirectCompare ||
                string.Equals(intent.IntentType, "compare", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(intent.RouteFlow, ChatFlowType.Compare, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (mentionedCount >= 2)
            {
                var text = NormalizeText(message ?? string.Empty);

                return text.Contains(" voi ") ||
                       text.Contains(" va ") ||
                       text.Contains(" hay ") ||
                       text.Contains(" so voi ") ||
                       text.Contains("so sanh") ||
                       text.Contains("khac nhau");
            }

            return false;
        }
        private static bool IsProductLookupIntent(ParsedIntent? intent)
        {
            if (intent == null)
                return false;

            if (intent.IsProductCountQuery ||
                intent.IsProductSearch ||
                string.Equals(intent.IntentType, "product_search", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(intent.RouteFlow, ChatFlowType.ProductSearch, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return intent.IsDirectProductLookup ||
                   string.Equals(intent.IntentType, "product_lookup", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(intent.RouteFlow, ChatFlowType.ProductLookup, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(intent.FollowUpType, "lookup_followup", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(intent.LookupTargetType, "product", StringComparison.OrdinalIgnoreCase);
        }
        private static bool IsExplicitProductSearchRequest(string message, ParsedIntent? intent)
        {
            if (intent == null)
                return false;
            if (LooksLikeGeneralPolicyQuestion(message) ||
    LooksLikeSimplePolicyQuestion(message) ||
    LooksLikeInformationalPolicyQuestion(message) ||
    LooksLikeServicePolicyQuestion(message))
            {
                return false;
            }
            if (intent.IsDirectProductLookup ||
     string.Equals(intent.IntentType, "product_lookup", StringComparison.OrdinalIgnoreCase) ||
     string.Equals(intent.RouteFlow, ChatFlowType.ProductLookup, StringComparison.OrdinalIgnoreCase) ||
     string.Equals(intent.FollowUpType, "lookup_followup", StringComparison.OrdinalIgnoreCase) ||
     string.Equals(intent.LookupTargetType, "product", StringComparison.OrdinalIgnoreCase) ||
     (intent.MentionedProducts != null && intent.MentionedProducts.Count > 0))
            {
                return false;
            }
            if (string.Equals(intent.IntentType, "product_search", StringComparison.OrdinalIgnoreCase) ||
                intent.IsProductSearch ||
                string.Equals(intent.RouteFlow, ChatFlowType.ProductSearch, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var text = NormalizeText(message);

            bool hasRecommendationCue =
                text.Contains("tu van") ||
                text.Contains("goi y") ||
                text.Contains("phu hop") ||
                text.Contains("nen mua") ||
                text.Contains("chon xe") ||
                text.Contains("xe nao tot") ||
                text.Contains("xe nao hop");

            bool hasBudgetOrNeedCue =
                Regex.IsMatch(text, @"\d+", RegexOptions.IgnoreCase) ||
                text.Contains("trieu") ||
                text.Contains("khoang") ||
                text.Contains("tam") ||
                text.Contains("duoi") ||
                text.Contains("tren") ||
                text.Contains("cho nam") ||
                text.Contains("cho nu") ||
                text.Contains("di hoc") ||
                text.Contains("di lam") ||
                text.Contains("tiet kiem xang");

            if (hasRecommendationCue || hasBudgetOrNeedCue)
                return false;

            bool asksCatalog =
                text.Contains("shop co") ||
                text.Contains("cua hang co") ||
                text.Contains("ben minh co") ||
                text.Contains("ben minh ban") ||
                text.Contains("shop ban") ||
                text.Contains("co nhung xe nao") ||
                text.Contains("co nhung xe gi") ||
                text.Contains("co xe nao") ||
                text.Contains("co xe gi") ||
                text.Contains("liet ke") ||
                text.Contains("danh sach") ||
                text.Contains("tat ca xe") ||
                text.Contains("toan bo xe") ||
                text.Contains("co cac hang nao") ||
                text.Contains("co nhung hang nao") ||
                text.Contains("cac hang xe") ||
                text.Contains("hang xe nao") ||
                Regex.IsMatch(text, @"\b(honda|yamaha|suzuki|sym|piaggio)\b\s+(co\s+)?(xe|mau|san pham)\s+(nao|gi)\b", RegexOptions.IgnoreCase) ||
                Regex.IsMatch(text, @"\bxe\s+(honda|yamaha|suzuki|sym|piaggio)\b", RegexOptions.IgnoreCase) ||
                Regex.IsMatch(text, @"^xe\s+(tay ga|ga|so|con tay)$", RegexOptions.IgnoreCase);

            return asksCatalog;
        }
        private static void NormalizeExplicitProductSearchIntent(
    string normalizedMessage,
    ParsedIntent intent,
    CustomerPreferenceProfile profile)
        {
            if (intent == null)
                return;

            intent.IntentType = "product_search";
            intent.IsProductSearch = true;
            intent.IsOpenRecommendation = false;
            intent.IsFollowUp = false;
            intent.FollowUpType = null;

            intent.Action = ConversationAction.None;
            intent.KeepConstraints = false;
            intent.ExcludePreviousProducts = false;
            intent.ExcludePreviousBrands = false;

            intent.HasFreshConsultationSignal = false;
            intent.HasExpandRecommendationSignal = false;
            intent.HasNarrowRefinementSignal = false;

            intent.ExcludedProducts.Clear();

            if (!MessageHasExplicitNegativeBrand(normalizedMessage) &&
    !LooksLikeOtherBrandSearch(normalizedMessage))
            {
                intent.ExcludedBrands.Clear();
            }

            if (!MessageHasExplicitNegativeCategory(normalizedMessage))
                intent.ExcludedCategories.Clear();

            if (!MessageHasExplicitCategory(normalizedMessage))
                intent.Category = null;

            if (!MessageHasExplicitBrand(normalizedMessage))
                intent.Brand = null;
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
        private static bool MessageHasExplicitCategory(string message)
        {
            var text = NormalizeText(message);

            return text.Contains("xe so") ||
                   text.Contains("xe ga") ||
                   text.Contains("con tay") ||
                   text.Contains("tay ga");
        }
        private static bool IsFreshBrandOnlyRequestByText(string message, ParsedIntent intent)
        {
            if (intent == null)
                return false;

            var text = NormalizeText(message);

            bool hasFreshPhrase =
                text.Contains("tu van") ||
                text.Contains("goi y") ||
                text.Contains("nen mua") ||
                text.Contains("chon xe") ||
                text.Contains("tim xe");

            if (!hasFreshPhrase)
                return false;

            if (!MessageHasExplicitBrand(message))
                return false;

            if (MessageHasExplicitCategory(message))
                return false;

            if (MessageHasExplicitPrice(message))
                return false;

            if (text.Contains("cho nam") ||
                text.Contains("cho nu") ||
                text.Contains("cho nữ") ||
                text.Contains("di lam") ||
                text.Contains("di hoc") ||
                text.Contains("tiet kiem xang") ||
                text.Contains("cop rong") ||
                text.Contains("de di") ||
                text.Contains("de lai") ||
                text.Contains("de chong chan"))
            {
                return false;
            }

            return true;
        }
        private static bool LooksLikeInformationalPolicyQuestion(string message)
        {
            var text = NormalizeText(message);
            var topic = DetectPolicyTopic(text);

            if (topic == PolicyTopic.Unknown)
                return false;

            return HasQuestionSignal(text) || LooksLikeStrongPolicyQuestion(text);
        }
        private static bool LooksLikeSimplePolicyQuestion(string message)
        {
            var text = NormalizeText(message);
            var topic = DetectPolicyTopic(text);

            if (topic == PolicyTopic.Unknown)
                return false;

            return HasQuestionSignal(text) || LooksLikeStrongPolicyQuestion(text);
        }
        private static void ResetOldRecommendationConstraintsForFreshBrandOnly(ParsedIntent intent)
        {
            if (intent == null)
                return;

            intent.Category = null;
            intent.Target = null;

            intent.PriceMin = null;
            intent.PriceMax = null;
            intent.TargetPrice = null;
            intent.FilterType = PriceFilterType.None;

            intent.ForWork = false;
            intent.ForSchool = false;
            intent.ForCity = false;
            intent.ForTour = false;

            intent.WantsFuelSaving = false;
            intent.WantsLargeStorage = false;
            intent.WantsEasyControl = false;
            intent.NeedsLowSeat = false;

            intent.PrefersMaleStyle = false;
            intent.PrefersFemaleStyle = false;

            intent.ComparisonFeature = null;

            intent.RequestedStyles.Clear();
            intent.ExcludedCategories.Clear();
            intent.ExcludedProducts.Clear();

            intent.IsFollowUp = false;
            intent.FollowUpType = null;
            intent.HasNarrowRefinementSignal = false;
            intent.HasExpandRecommendationSignal = false;
            intent.HasFreshConsultationSignal = true;
        }
        private static bool MessageAsksForCheaperOption(string message)
        {
            var text = NormalizeText(message);

            return text.Contains("re hon") ||
                Regex.IsMatch(text, @"r.\s*hon", RegexOptions.IgnoreCase) ||
text.Contains("gia mem hon") ||
                   text.Contains("mem hon") ||
                   text.Contains("gia thap hon") ||
                   text.Contains("thap hon") ||
                   text.Contains("it tien hon") ||
                   text.Contains("tiet kiem hon") ||
                   text.Contains("co mau nao re hon") ||
                   text.Contains("mau nao re hon") ||
                   text.Contains("xe nao re hon");
        }
        private static bool MessageHasExplicitBrand(string message)
        {
            var text = NormalizeText(message);

            return text.Contains("honda") ||
                   text.Contains("hoda") ||
                   text.Contains("honad") ||
                   text.Contains("hond") ||

                   text.Contains("yamaha") ||
                   text.Contains("yamha") ||
                   text.Contains("yamah") ||
                   text.Contains("yamaa") ||

                   text.Contains("suzuki") ||
                   text.Contains("suzki") ||

                   text.Contains("sym") ||

                   text.Contains("piaggio") ||
                   text.Contains("piago") ||
                   text.Contains("piagio");
        }
        private static bool ShouldRecoverPriceFollowUp(
    string message,
    ParsedIntent intent,
    CustomerPreferenceProfile profile)
        {
            if (intent == null || profile == null)
                return false;

            if (!profile.HasActiveRecommendationContext)
                return false;

            var text = NormalizeText(message);

            bool hasPricePhrase =
                text.Contains("trieu") ||
                text.Contains("tam") ||
                text.Contains("khoang") ||
                text.Contains("duoi") ||
                text.Contains("tren");

            return hasPricePhrase && (intent.IsOutOfScope || intent.IsNoise || intent.IntentType == "out_of_scope");
        }
        private static void NormalizeRequestMetadata(ChatRequest request)
        {
            request.Channel = string.IsNullOrWhiteSpace(request.Channel)
                ? "web"
                : request.Channel.Trim();

            if (!string.IsNullOrWhiteSpace(request.UserId))
            {
                request.UserId = request.UserId.Trim();
            }

            if (!string.IsNullOrWhiteSpace(request.Phone))
            {
                request.Phone = request.Phone.Trim();
            }
        }
        private static bool MessageMentionsWork(string message)
        {
            var text = NormalizeText(message);
            return text.Contains("di lam") || text.Contains("cong so");
        }

        private static bool MessageMentionsSchool(string message)
        {
            var text = NormalizeText(message);
            return text.Contains("di hoc") || text.Contains("sinh vien") || text.Contains("hoc sinh");
        }

        private static bool MessageMentionsFuelSaving(string message)
        {
            var text = NormalizeText(message);
            return text.Contains("tiet kiem xang") || text.Contains("it hao xang") || text.Contains("hao xang");
        }

        private static bool MessageMentionsLargeStorage(string message)
        {
            var text = NormalizeText(message);
            return text.Contains("cop rong") || text.Contains("de do") || text.Contains("chua do");
        }

        private static bool MessageMentionsEasyControl(string message)
        {
            var text = NormalizeText(message);
            return text.Contains("de di") || text.Contains("de lai") || text.Contains("de chay") ||
                   text.Contains("chong chan") || text.Contains("yen thap");
        }
        private static void ApplyConversationActionRules(
    ParsedIntent effectiveIntent,
    CustomerPreferenceProfile? profile)
        {
            if (effectiveIntent == null || profile == null)
                return;

            if (effectiveIntent.Action == ConversationAction.ChangeProduct ||
                string.Equals(effectiveIntent.FollowUpType, "change_product", StringComparison.OrdinalIgnoreCase))
            {
                effectiveIntent.IntentType = "refine";
                effectiveIntent.RouteFlow = ChatFlowType.Refinement;
                effectiveIntent.IsFollowUp = true;
                effectiveIntent.FollowUpType = "change_product";
                effectiveIntent.HasNarrowRefinementSignal = true;
                effectiveIntent.HasDeterministicProductIntent = true;
                effectiveIntent.ExcludePreviousProducts = true;
                effectiveIntent.KeepConstraints = true;

                effectiveIntent.IsDirectProductLookup = false;
                effectiveIntent.LookupField = null;
                effectiveIntent.LookupTargetType = null;
                if (profile.LastRecommendedProducts != null)
                {
                    foreach (var productName in profile.LastRecommendedProducts)
                    {
                        if (!string.IsNullOrWhiteSpace(productName))
                            effectiveIntent.ExcludedProducts.Add(productName);
                    }
                }

                if (profile.CurrentRecommendedProducts != null)
                {
                    foreach (var productName in profile.CurrentRecommendedProducts)
                    {
                        if (!string.IsNullOrWhiteSpace(productName))
                            effectiveIntent.ExcludedProducts.Add(productName);
                    }
                }
            }
        }
        private static FlowRoutingResult ApplyRoutingBiasFromTurnContext(
      FlowRoutingResult finalRouting,
      TurnContextBuildResult turnContext,
      ParsedIntent effectiveIntent,
      CustomerPreferenceProfile mergedProfile,
      string normalizedMessage)
        {
            if (!LooksLikeRelativeAlternativeRequest(normalizedMessage) &&
    (LooksLikeRankingFromCurrentRecommendationList(normalizedMessage) ||
     string.Equals(effectiveIntent?.FollowUpType, "rank_current_list", StringComparison.OrdinalIgnoreCase) ||
     effectiveIntent?.IsProductRankingQuery == true))
            {
                effectiveIntent.IntentType = "followup";
                effectiveIntent.RouteFlow = ChatFlowType.RecommendationFollowUp;
                effectiveIntent.IsFollowUp = true;
                effectiveIntent.FollowUpType = "rank_current_list";
                effectiveIntent.IsProductRankingQuery = true;
                effectiveIntent.ProductRankingType ??= ResolveRankingType(normalizedMessage);

                effectiveIntent.IsDirectCompare = false;
                effectiveIntent.IsDirectProductLookup = false;
                effectiveIntent.IsProductSearch = false;
                effectiveIntent.IsOpenRecommendation = false;
                effectiveIntent.LookupField = null;
                effectiveIntent.LookupTargetType = null;

                return new FlowRoutingResult
                {
                    FlowType = ChatFlowType.RecommendationFollowUp,
                    ShouldUseDeterministicFlow = true,
                    ShouldUseAiFallback = false,
                    ShouldUseRag = false,
                    Reason = "Rank product from current recommendation list"
                };
            }
            if (finalRouting == null)
                return new FlowRoutingResult();
            if (IsPolicyIntent(effectiveIntent) || LooksLikeStrongPolicyQuestion(normalizedMessage))
            {
                effectiveIntent.IntentType = "rag_policy";
                effectiveIntent.RouteFlow = ChatFlowType.RagPolicy;
                effectiveIntent.IsDirectProductLookup = false;
                effectiveIntent.IsProductSearch = false;
                effectiveIntent.LookupField = null;
                effectiveIntent.LookupTargetType = null;
                effectiveIntent.MentionedProducts.Clear();

                return new FlowRoutingResult
                {
                    FlowType = ChatFlowType.RagPolicy,
                    ShouldUseDeterministicFlow = true,
                    ShouldUseAiFallback = false,
                    ShouldUseRag = true,
                    Reason = "policy_guard_before_context_bias"
                };
            }
            if (turnContext == null)
                return finalRouting;
          
            if (ShouldPreserveOrderLookupFlow(normalizedMessage, mergedProfile))
            {
                finalRouting.FlowType = ChatFlowType.OrderLookup;
                finalRouting.ShouldUseDeterministicFlow = true;
                finalRouting.ShouldUseAiFallback = false;
                finalRouting.ShouldUseRag = false;
                finalRouting.Reason = "Forced by pending order lookup state";
                return finalRouting;
            }
            bool shouldKeepCompareFlow =
    string.Equals(effectiveIntent.IntentType, "compare", StringComparison.OrdinalIgnoreCase) ||
    string.Equals(effectiveIntent.RouteFlow, ChatFlowType.Compare, StringComparison.OrdinalIgnoreCase) ||
    effectiveIntent.IsDirectCompare ||
    (
        effectiveIntent.MentionedProducts != null &&
        effectiveIntent.MentionedProducts
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count() >= 2 &&
        LooksLikeExplicitCompareText(normalizedMessage)
    );

            if (shouldKeepCompareFlow)
            {
                effectiveIntent.IntentType = "compare";
                effectiveIntent.RouteFlow = ChatFlowType.Compare;
                effectiveIntent.IsDirectCompare = true;
                effectiveIntent.IsFollowUp = true;
                effectiveIntent.IsDirectProductLookup = false;
                effectiveIntent.IsProductSearch = false;
                effectiveIntent.LookupField = null;
                effectiveIntent.LookupTargetType = null;

                finalRouting.FlowType = ChatFlowType.Compare;
                finalRouting.ShouldUseDeterministicFlow = true;
                finalRouting.ShouldUseAiFallback = false;
                finalRouting.ShouldUseRag = false;
                finalRouting.Reason = "Preserve compare flow before context bias";

                return finalRouting;
            }
            if (string.Equals(effectiveIntent.IntentType, "refine", StringComparison.OrdinalIgnoreCase) ||
    string.Equals(effectiveIntent.FollowUpType, "change_product", StringComparison.OrdinalIgnoreCase))
            {
                finalRouting.FlowType = ChatFlowType.Refinement;
                finalRouting.ShouldUseDeterministicFlow = true;
                finalRouting.ShouldUseAiFallback = false;
                finalRouting.ShouldUseRag = false;
                finalRouting.Reason = "Refine/change_product overrides stale product_lookup route";
                return finalRouting;
            }
            bool isProductLookupFollowUp =
    effectiveIntent.IsDirectProductLookup ||
    string.Equals(effectiveIntent.IntentType, "product_lookup", StringComparison.OrdinalIgnoreCase) ||
    string.Equals(effectiveIntent.RouteFlow, ChatFlowType.ProductLookup, StringComparison.OrdinalIgnoreCase) ||
    string.Equals(effectiveIntent.FollowUpType, "lookup_followup", StringComparison.OrdinalIgnoreCase) ||
    string.Equals(effectiveIntent.LookupTargetType, "product", StringComparison.OrdinalIgnoreCase);

            if ((mergedProfile?.LastResolvedOrderId.HasValue == true ||
                 string.Equals(mergedProfile?.ActiveFlow, ChatFlowType.OrderLookup, StringComparison.OrdinalIgnoreCase)) &&
                LooksLikeOrderReferenceFollowUp(normalizedMessage))
            {
                finalRouting.FlowType = ChatFlowType.OrderLookup;
                finalRouting.ShouldUseDeterministicFlow = true;
                finalRouting.ShouldUseAiFallback = false;
                finalRouting.ShouldUseRag = false;
                finalRouting.Reason = "Order follow-up overrides product lookup bias";
                return finalRouting;
            }

            bool isSoftRecommendationRefinement =
    string.Equals(effectiveIntent.FollowUpType, "soft_preference", StringComparison.OrdinalIgnoreCase) ||
    LooksLikeSoftPreferenceRefinement(normalizedMessage);

            if (isProductLookupFollowUp && LooksLikeExplicitProductLookupOverride(normalizedMessage))
            {
                finalRouting.FlowType = ChatFlowType.ProductLookup;
                finalRouting.ShouldUseDeterministicFlow = true;
                finalRouting.ShouldUseAiFallback = false;
                finalRouting.ShouldUseRag = false;
                finalRouting.Reason = "Explicit product lookup overrides recommendation bias";
                return finalRouting;
            }
            if (LooksLikeCompareChoiceQuestion(normalizedMessage))
            {
                effectiveIntent.IntentType = "compare";
                effectiveIntent.RouteFlow = ChatFlowType.Compare;
                effectiveIntent.IsDirectCompare = true;
                effectiveIntent.IsFollowUp = true;
                effectiveIntent.FollowUpType = "compare_feature";
                effectiveIntent.LookupField = null;
                effectiveIntent.IsDirectProductLookup = false;

                finalRouting.FlowType = ChatFlowType.Compare;
                finalRouting.ShouldUseDeterministicFlow = true;
                finalRouting.ShouldUseAiFallback = false;
                finalRouting.ShouldUseRag = false;
                finalRouting.Reason = "Preserve compare choice question before soft refinement bias";

                return finalRouting;
            }
            if (isSoftRecommendationRefinement &&
                mergedProfile?.HasActiveRecommendationContext == true &&
                !mergedProfile.HasActiveCompareContext)
            {
                finalRouting.FlowType = ChatFlowType.Refinement;
                finalRouting.ShouldUseDeterministicFlow = true;
                finalRouting.ShouldUseAiFallback = false;
                finalRouting.ShouldUseRag = false;
                finalRouting.Reason = "Soft preference refinement overrides product lookup bias";
                return finalRouting;
            }
            if (isProductLookupFollowUp)
            {
                finalRouting.FlowType = ChatFlowType.ProductLookup;
                finalRouting.ShouldUseDeterministicFlow = true;
                finalRouting.ShouldUseAiFallback = false;
                finalRouting.ShouldUseRag = false;
                finalRouting.Reason = "Product lookup follow-up overrides search bias";
                return finalRouting;
            }
            bool isCompareFollowUpInActiveCompareContext =
    mergedProfile?.HasActiveCompareContext == true &&
    mergedProfile.LastComparedProducts != null &&
    mergedProfile.LastComparedProducts.Count >= 2 &&
   LooksLikeCompareFollowUpInActiveCompareContext(
    normalizedMessage,
    effectiveIntent);
            bool isExplicitCurrentTurnCatalogIntent =
    effectiveIntent.IsProductCountQuery ||
    effectiveIntent.IsProductSearch ||
    effectiveIntent.IsDirectProductLookup ||
    string.Equals(effectiveIntent.IntentType, "product_search", StringComparison.OrdinalIgnoreCase) ||
    string.Equals(effectiveIntent.IntentType, "product_lookup", StringComparison.OrdinalIgnoreCase) ||
    string.Equals(effectiveIntent.RouteFlow, ChatFlowType.ProductSearch, StringComparison.OrdinalIgnoreCase) ||
    string.Equals(effectiveIntent.RouteFlow, ChatFlowType.ProductLookup, StringComparison.OrdinalIgnoreCase);
            if (effectiveIntent.IsProductSearch ||
    effectiveIntent.IsProductCountQuery ||
    string.Equals(effectiveIntent.IntentType, "product_search", StringComparison.OrdinalIgnoreCase) ||
    string.Equals(effectiveIntent.RouteFlow, ChatFlowType.ProductSearch, StringComparison.OrdinalIgnoreCase))
            {
                finalRouting.FlowType = ChatFlowType.ProductSearch;
                finalRouting.ShouldUseDeterministicFlow = true;
                finalRouting.ShouldUseAiFallback = false;
                finalRouting.ShouldUseRag = false;
                finalRouting.Reason = "Explicit product search overrides turn context bias";
                return finalRouting;
            }
            if (isExplicitCurrentTurnCatalogIntent && !isCompareFollowUpInActiveCompareContext)
            {
                finalRouting.FlowType = effectiveIntent.IsDirectProductLookup
                    ? ChatFlowType.ProductLookup
                    : ChatFlowType.ProductSearch;

                finalRouting.ShouldUseDeterministicFlow = true;
                finalRouting.ShouldUseAiFallback = false;
                finalRouting.ShouldUseRag = false;
                finalRouting.Reason = "Explicit catalog/search intent overrides turn context bias";

                return finalRouting;
            }
            if (string.Equals(turnContext.GoalContinuity, "refine", StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals(finalRouting.FlowType, ChatFlowType.Unknown, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(finalRouting.FlowType, ChatFlowType.ProductSearch, StringComparison.OrdinalIgnoreCase))
                {
                    finalRouting.FlowType = ChatFlowType.Refinement;
                    finalRouting.Reason = "turn_context_refine_bias";
                    finalRouting.ShouldUseAiFallback = false;
                    return finalRouting;
                }
            }

            if (string.Equals(turnContext.GoalContinuity, "continue", StringComparison.OrdinalIgnoreCase))
            {
                bool hasCurrentTurnDomainSignal =
                    effectiveIntent.IsDirectProductLookup ||
                    effectiveIntent.IsProductSearch ||
                    effectiveIntent.IsOpenRecommendation ||
                    effectiveIntent.IsDirectCompare ||
                    effectiveIntent.IsOrderLookup ||
                    !string.IsNullOrWhiteSpace(effectiveIntent.Brand) ||
                    !string.IsNullOrWhiteSpace(effectiveIntent.Category) ||
                    !string.IsNullOrWhiteSpace(effectiveIntent.Target) ||
                    effectiveIntent.PriceMin.HasValue ||
                    effectiveIntent.PriceMax.HasValue ||
                    effectiveIntent.TargetPrice.HasValue ||
                    (effectiveIntent.MentionedProducts?.Count > 0);

                if (mergedProfile.HasActiveRecommendationContext &&
                    string.Equals(finalRouting.FlowType, ChatFlowType.Unknown, StringComparison.OrdinalIgnoreCase) &&
                    hasCurrentTurnDomainSignal &&
                    !effectiveIntent.IsOutOfScope &&
                    !effectiveIntent.IsNoise &&
                    !effectiveIntent.IsAck)
                {
                    finalRouting.FlowType = ChatFlowType.Recommendation;
                    finalRouting.Reason = "turn_context_continue_bias";
                    finalRouting.ShouldUseAiFallback = false;
                    return finalRouting;
                }
            }

            if (string.Equals(turnContext.GoalContinuity, "pivot", StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals(finalRouting.FlowType, ChatFlowType.Unknown, StringComparison.OrdinalIgnoreCase))
                {
                    if (effectiveIntent.IsDirectCompare)
                    {
                        finalRouting.FlowType = ChatFlowType.Compare;
                        finalRouting.Reason = "turn_context_pivot_compare_bias";
                        finalRouting.ShouldUseAiFallback = false;
                        return finalRouting;
                    }

                    if (effectiveIntent.IsDirectProductLookup)
                    {
                        finalRouting.FlowType = ChatFlowType.ProductLookup;
                        finalRouting.Reason = "turn_context_pivot_lookup_bias";
                        finalRouting.ShouldUseAiFallback = false;
                        return finalRouting;
                    }

                    if (effectiveIntent.IsProductSearch)
                    {
                        finalRouting.FlowType = ChatFlowType.ProductSearch;
                        finalRouting.Reason = "turn_context_pivot_search_bias";
                        finalRouting.ShouldUseAiFallback = false;
                        return finalRouting;
                    }
                }
            }

            return finalRouting;
        }

        private static bool LooksLikeOrderReferenceFollowUp(string message)
        {
            var text = NormalizeText(message);

            return text.Contains("don nay") ||
                   text.Contains("don do") ||
                   text.Contains("ma nay") ||
                   text.Contains("ma do") ||
                   text.Contains("giao chua") ||
                   text.Contains("dang giao chua") ||
                   text.Contains("trang thai sao") ||
                   text.Contains("tinh trang sao") ||
                   text.Contains("thanh toan chua") ||
                   text.Contains("da thanh toan") ||
                   text.Contains("tra tien chua");
        }
        private static bool ShouldPreserveOrderLookupFlow(
    string normalizedMessage,
    CustomerPreferenceProfile? profile)
        {
            if (profile == null)
                return false;

            var text = NormalizeText(normalizedMessage);

            bool hasOrderContext =
                profile.HasPendingOrderLookup ||
                string.Equals(profile.ActiveFlow, ChatFlowType.OrderLookup, StringComparison.OrdinalIgnoreCase) ||
                profile.PendingOrderId.HasValue ||
                !string.IsNullOrWhiteSpace(profile.PendingOrderPhone);

            if (!hasOrderContext)
                return false;

            bool looksLikePhone = Regex.IsMatch(text, @"^0\d{9}$");
            bool looksLikeBareOrderId = Regex.IsMatch(text, @"^(?:#\s*)?(?:dh\s*)?\d{1,9}$", RegexOptions.IgnoreCase);
            bool looksLikeOrderFollowUp = LooksLikeOrderReferenceFollowUp(text);

            return looksLikePhone || looksLikeBareOrderId || looksLikeOrderFollowUp;
        }
        private static bool LooksLikeExplicitProductLookupOverride(string message)
        {
            var text = NormalizeText(message);
            if (string.IsNullOrWhiteSpace(text))
                return false;

            bool hasLookupCue =
                Regex.IsMatch(text, @"\b(cho\s+xem|xem|gia\s+xe|gia|con\s+hang|ton\s+kho)\b", RegexOptions.IgnoreCase) ||
                Regex.IsMatch(text, @"\b.+\s+(?:con\s+hang|con|co)\s+(?:khong|ko|k)\b", RegexOptions.IgnoreCase);

            if (!hasLookupCue)
                return false;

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

            return MessageHasExplicitBrand(candidate) || tokens.Any(t => t.Any(char.IsDigit));
        }
        private static bool ShouldUseContextualClassifier(
            string message,
            ParsedIntent intent,
            CustomerPreferenceProfile profile)
        {
            if (string.IsNullOrWhiteSpace(message))
                return false;

            // Nếu intent đã rõ → không cần classifier
            if (intent.IsProductSearch ||
                intent.IsDirectProductLookup ||
                !string.IsNullOrWhiteSpace(intent.Brand) ||
                !string.IsNullOrWhiteSpace(intent.Category))
            {
                return false;
            }

            // Nếu đang có context → nên dùng
            if (profile.HasActiveRecommendationContext ||
                profile.HasActiveCompareContext)
            {
                return true;
            }

            // Follow-up thường mơ hồ
            if (intent.IsFollowUp)
                return true;

            var text = NormalizeText(message);

            return text.Contains("con nao tot") ||
                text.Contains("nen chon gi") ||
                text.Contains("loai nao") ||
                text.Contains("so sanh") ||
                text.Contains("khac nhau");
        }
    //     private async Task<FlowRoutingResult> ApplyContextualClassifierAsync(
    //         string conversationId,
    //         string normalizedMessage,
    //         ParsedIntent effectiveIntent,
    //         CustomerPreferenceProfile profile,
    //         FlowRoutingResult finalRouting)
    //     {
    //         if ((effectiveIntent.IsDirectProductLookup || !string.IsNullOrWhiteSpace(effectiveIntent.LookupField)) &&
    //         effectiveIntent.MentionedProducts != null &&
    //         effectiveIntent.MentionedProducts.Count > 0)
    //         {
    //             return new FlowRoutingResult
    //             {
    //                 FlowType = ChatFlowType.ProductLookup,
    //                 Reason = "explicit_product_lookup_guard",
    //                 ShouldUseAiFallback = false
    //             };
    //         }
    //         _logger.LogWarning(
    // "CONTEXTUAL CLASSIFIER CHECK => Message={Message}, ShouldUse={ShouldUse}, ActiveRec={ActiveRec}, ActiveCompare={ActiveCompare}",
    // normalizedMessage,
    // ShouldUseContextualClassifier(normalizedMessage, effectiveIntent, profile),
    // profile.HasActiveRecommendationContext,
    // profile.HasActiveCompareContext);

    //         if (string.Equals(finalRouting.FlowType, ChatFlowType.Compare, StringComparison.OrdinalIgnoreCase))
    //             return finalRouting;

    //         if (!ShouldUseContextualClassifier(normalizedMessage, effectiveIntent, profile))
    //             return finalRouting;

    //         var decision = await _contextualIntentClassifier.ClassifyAsync(
    //  normalizedMessage,
    //  effectiveIntent,
    //  profile);

    //         if (decision == null || decision.Confidence < 0.70)
    //         {
    //             var fallbackRouting = TryBuildDeterministicContextualFallback(
    //                 normalizedMessage,
    //                 effectiveIntent,
    //                 profile,
    //                 finalRouting);

    //             return fallbackRouting ?? finalRouting;
    //         }
    //         _logger.LogInformation(
    //             "Contextual classifier decision. ConversationId={ConversationId}, Flow={Flow}, Action={Action}, Confidence={Confidence}, Reason={Reason}",
    //             conversationId,
    //             decision.Flow,
    //             decision.Action,
    //             decision.Confidence,
    //             decision.Reason);

    //         ApplyContextualDecisionToIntent(effectiveIntent, decision);

    //         if (string.Equals(decision.Flow, "refinement", StringComparison.OrdinalIgnoreCase))
    //         {
    //             ClearCompareContextIfNeeded(profile);
    //             if (string.Equals(decision.Action, "switch_brand", StringComparison.OrdinalIgnoreCase))
    //             {
    //                 var text = NormalizeText(normalizedMessage);

    //                 bool messageMentionsFeature =
    //                     text.Contains("cop rong") ||
    //                     text.Contains("tiet kiem xang") ||
    //                     text.Contains("de chong chan") ||
    //                     text.Contains("yen thap") ||
    //                     text.Contains("de di");

    //                 bool isStrongDirectionChange =
    //                     text.Contains("honda") ||
    //                     text.Contains("yamaha") ||
    //                     text.Contains("suzuki") ||
    //                     text.Contains("sym") ||
    //                     text.Contains("piaggio");
    //                 bool shouldKeepFeature =
    //                     messageMentionsFeature
    //                     || (!isStrongDirectionChange && decision.ShouldKeepPreviousFeature == true);

    //                 if (!shouldKeepFeature)
    //                 {
    //                     profile.WantsLargeStorage = false;
    //                     profile.WantsFuelSaving = false;
    //                     profile.NeedsLowSeat = false;
    //                     profile.WantsEasyControl = false;

    //                     effectiveIntent.WantsLargeStorage = false;
    //                     effectiveIntent.WantsFuelSaving = false;
    //                     effectiveIntent.NeedsLowSeat = false;
    //                     effectiveIntent.WantsEasyControl = false;
    //                     effectiveIntent.ComparisonFeature = null;
    //                 }
    //             }
    //             return new FlowRoutingResult
    //             {
    //                 FlowType = ChatFlowType.Refinement,
    //                 Reason = $"ContextualLLM:{decision.Action}",
    //                 ShouldUseAiFallback = false
    //             };
    //         }

    //         if (string.Equals(decision.Flow, "compare", StringComparison.OrdinalIgnoreCase))
    //         {
    //             return new FlowRoutingResult
    //             {
    //                 FlowType = ChatFlowType.Compare,
    //                 Reason = $"ContextualLLM:{decision.Action}",
    //                 ShouldUseAiFallback = false
    //             };
    //         }

    //         if (string.Equals(decision.Flow, "recommendation", StringComparison.OrdinalIgnoreCase))
    //         {
    //             ClearCompareContextIfNeeded(profile);

    //             return new FlowRoutingResult
    //             {
    //                 FlowType = ChatFlowType.Recommendation,
    //                 Reason = $"ContextualLLM:{decision.Action}",
    //                 ShouldUseAiFallback = false
    //             };
    //         }

    //         if (string.Equals(decision.Flow, "out_of_scope", StringComparison.OrdinalIgnoreCase))
    //         {
    //             effectiveIntent.IsOutOfScope = true;

    //             return new FlowRoutingResult
    //             {
    //                 FlowType = ChatFlowType.OutOfScope,
    //                 Reason = "ContextualLLM:out_of_scope",
    //                 ShouldUseAiFallback = false
    //             };
    //         }

    //         return finalRouting;
    //     }
        private static void ApplyContextualDecisionToIntent(
    ParsedIntent intent,
    ContextualIntentDecision decision)
        {
            if (intent == null || decision == null)
                return;

            intent.IsFollowUp = true;

            switch (decision.Action)
            {
                case "refine_feature":
                    intent.ComparisonFeature ??= "feature";
                    break;

                case "alternative":
                    intent.ComparisonFeature = "alternative";
                    intent.HasExpandRecommendationSignal = true;
                    break;

                case "decide_best":
                    intent.ComparisonFeature = "decide_best";
                    intent.HasNarrowRefinementSignal = true;
                    break;

                case "switch_brand":
                    intent.IsBrandSwitch = true;
                    intent.FollowUpType = "switch_brand";
                    intent.HasNarrowRefinementSignal = true;

                    if (decision.ShouldKeepPreviousFeature == false)
                    {
                        intent.WantsLargeStorage = false;
                        intent.WantsFuelSaving = false;
                        intent.NeedsLowSeat = false;
                        intent.WantsEasyControl = false;
                        intent.ComparisonFeature = null;
                    }

                    break;
                case "switch_category":
                    intent.HasNarrowRefinementSignal = true;
                    break;

                case "compare_products":
                    intent.IsDirectCompare = true;
                    break;

                case "out_of_scope":
                    intent.IsOutOfScope = true;
                    break;
            }
        }
        private static FlowRoutingResult? TryBuildDeterministicContextualFallback(
      string normalizedMessage,
      ParsedIntent intent,
      CustomerPreferenceProfile profile,
      FlowRoutingResult currentRouting)
        {
            var text = NormalizeText(normalizedMessage);

            if (profile == null || !profile.HasActiveRecommendationContext)
                return null;

            bool hasExplicitCompare =
                text.Contains("so sanh") ||
                text.Contains("so voi") ||
                text.Contains("khac nhau") ||
                intent.IsDirectCompare ||
                string.Equals(intent.IntentType, "compare", StringComparison.OrdinalIgnoreCase);

            if (hasExplicitCompare)
                return null;

            if (text.Contains("cop rong"))
            {
                intent.IsFollowUp = true;
                intent.WantsLargeStorage = true;
                intent.ComparisonFeature = "storage";

                return new FlowRoutingResult
                {
                    FlowType = ChatFlowType.Refinement,
                    Reason = "fallback_contextual_refine_storage",
                    ShouldUseAiFallback = false
                };
            }

            if (text.Contains("mau khac") || text.Contains("xe khac") || text.Contains("khac di"))
            {
                intent.IsFollowUp = true;
                intent.ComparisonFeature = "alternative";
                intent.HasExpandRecommendationSignal = true;

                return new FlowRoutingResult
                {
                    FlowType = ChatFlowType.Refinement,
                    Reason = "fallback_contextual_alternative",
                    ShouldUseAiFallback = false
                };
            }

            if (text.Contains("xe nao on") || text.Contains("mau nao on") || text.Contains("chon xe nao"))
            {
                intent.IsFollowUp = true;
                intent.ComparisonFeature = "decide_best";
                intent.HasNarrowRefinementSignal = true;

                return new FlowRoutingResult
                {
                    FlowType = ChatFlowType.Refinement,
                    Reason = "fallback_contextual_decide_best",
                    ShouldUseAiFallback = false
                };
            }

            return null;
        }
        private static bool IsResetCommand(string? message)
        {
            var text = NormalizeText(message);
            return text == "reset" ||
                   text == "lam lai" ||
                   text == "làm lại" ||
                   text == "bat dau lai" ||
                   text == "bắt đầu lại";
        }
        private static string BuildRecommendationSnapshot(CustomerPreferenceProfile? profile)
        {
            if (profile == null)
                return "";

            var parts = new List<string>();

            if (!string.IsNullOrWhiteSpace(profile.PreferredCategory))
                parts.Add(profile.PreferredCategory);

            if (!string.IsNullOrWhiteSpace(profile.PreferredBrand))
                parts.Add(profile.PreferredBrand);

            if (profile.TargetPrice.HasValue)
                parts.Add($"khoảng {profile.TargetPrice.Value:0} VNĐ");

            if (profile.PriceMin.HasValue && profile.PriceMax.HasValue)
                parts.Add($"từ {profile.PriceMin.Value:0} đến {profile.PriceMax.Value:0} VNĐ");

            if (!string.IsNullOrWhiteSpace(profile.Target))
                parts.Add(profile.Target);

            return string.Join(", ", parts);
        }
        private static bool LooksLikeHumanSupportOrAfterSalesRequest(string message)
        {
            var text = NormalizeText(message);

            string[] strongHumanSupportKeywords =
            {
        "bao hanh",
        "loi xe",
        "xe bi loi",
        "hong xe",

        "doi tra",
        "doi xe",
        "muon doi xe",
        "hoan tien",
        "khieu nai",

        "loi thanh toan",
        "thanh toan loi",
        "thanh toan bi loi",
        "khong thanh toan duoc",

        "loi chuyen khoan",
        "chuyen khoan loi",
        "chuyen khoan bi loi",
        "khong chuyen khoan duoc",

        "gap nhan vien",
        "muon gap nhan vien",
        "nhan vien tu van",
        "gap admin",
        "admin",
        "ho tro truc tiep"
    };

            return strongHumanSupportKeywords.Any(k => text.Contains(k));
        }
        private static bool IsBudgetExpansionIntent(ParsedIntent? intent)
        {
            if (intent == null)
                return false;

            return string.Equals(intent.IntentType, "refine", StringComparison.OrdinalIgnoreCase) &&
                   (
                       string.Equals(intent.FollowUpType, "expand", StringComparison.OrdinalIgnoreCase) ||
                       string.Equals(intent.FollowUpType, "expand_recommendation", StringComparison.OrdinalIgnoreCase) ||
                       intent.HasExpandRecommendationSignal
                   );
        }
        private static string BuildHumanSupportReply(string message)
        {
            var text = NormalizeText(message);

            if (text.Contains("bao hanh") ||
                text.Contains("loi xe") ||
                text.Contains("xe bi loi") ||
                text.Contains("hong xe"))
            {
                return "Rất tiếc vì xe của bạn đang gặp vấn đề. Với trường hợp bảo hành hoặc lỗi xe, nhân viên cần kiểm tra tình trạng xe, thời gian mua và chính sách áp dụng. Bạn có thể bấm **Gặp nhân viên** để được hỗ trợ trực tiếp nhé.";
            }

            if (text.Contains("doi tra") ||
                text.Contains("doi xe") ||
                text.Contains("muon doi xe"))
            {
                return "Với yêu cầu đổi xe hoặc đổi trả, nhân viên cần kiểm tra thông tin đơn hàng và chính sách áp dụng. Bạn có thể bấm **Gặp nhân viên** để được hỗ trợ chính xác hơn nhé.";
            }

            if (text.Contains("hoan tien"))
            {
                return "Với yêu cầu hoàn tiền, nhân viên cần kiểm tra giao dịch và thông tin đơn hàng cụ thể. Bạn có thể bấm **Gặp nhân viên** để được hỗ trợ an toàn và chính xác hơn nhé.";
            }

            if (text.Contains("khieu nai"))
            {
                return "Mình đã ghi nhận bạn muốn khiếu nại. Trường hợp này cần nhân viên kiểm tra trực tiếp thông tin đơn hàng và nội dung khiếu nại. Bạn có thể bấm **Gặp nhân viên** để được hỗ trợ nhé.";
            }

            if (text.Contains("loi thanh toan") ||
                text.Contains("thanh toan loi") ||
                text.Contains("thanh toan bi loi") ||
                text.Contains("khong thanh toan duoc") ||
                text.Contains("loi chuyen khoan") ||
                text.Contains("chuyen khoan loi") ||
                text.Contains("chuyen khoan bi loi") ||
                text.Contains("khong chuyen khoan duoc"))
            {
                return "Với sự cố thanh toán hoặc chuyển khoản, nhân viên cần kiểm tra giao dịch cụ thể để hỗ trợ an toàn. Bạn có thể bấm **Gặp nhân viên** để được hỗ trợ trực tiếp nhé.";
            }

            if (text.Contains("gap nhan vien") ||
                text.Contains("muon gap nhan vien") ||
                text.Contains("nhan vien tu van") ||
                text.Contains("gap admin") ||
                text.Contains("admin") ||
                text.Contains("ho tro truc tiep"))
            {
                return "Bạn có thể bấm **Gặp nhân viên** để được nhân viên tư vấn hỗ trợ trực tiếp nhé.";
            }

            return "Vấn đề này có thể cần nhân viên kiểm tra trực tiếp. Bạn có thể bấm **Gặp nhân viên** để được hỗ trợ chi tiết hơn nhé.";
        }
        private static bool IsStrongStandaloneIntent(ParsedIntent? intent)
        {
            if (intent == null)
                return false;

            if (intent.IsOrderLookup ||
                string.Equals(intent.IntentType, "order_lookup", StringComparison.OrdinalIgnoreCase))
                return true;

            if ((intent.IsDirectProductLookup ||
                 string.Equals(intent.IntentType, "product_lookup", StringComparison.OrdinalIgnoreCase)) &&
                intent.MentionedProducts != null &&
                intent.MentionedProducts.Count > 0)
                return true;

            if ((intent.IsDirectCompare ||
                 string.Equals(intent.IntentType, "compare", StringComparison.OrdinalIgnoreCase)) &&
                intent.MentionedProducts != null &&
                intent.MentionedProducts
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Count() >= 2)
                return true;

            return false;
        }
        private async Task<string?> TryGetRagContextAsync(ChatOrchestrationContext context)
        {
            if (context.FinalRouting?.ShouldUseRag != true)
                return null;

            var flowType = context.FinalRouting?.FlowType;

            bool allowed =
                string.Equals(flowType, ChatFlowType.Recommendation, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(flowType, ChatFlowType.RagPolicy, StringComparison.OrdinalIgnoreCase);

            if (!allowed)
                return null;

            try
            {
                var ragQuery = !string.IsNullOrWhiteSpace(context.SemanticQuery)
     ? context.SemanticQuery
     : context.NormalizedMessage;

                if (string.Equals(context.FinalRouting?.FlowType, ChatFlowType.RagPolicy, StringComparison.OrdinalIgnoreCase))
                {
                    ragQuery = BuildExpandedRagPolicyQuery(
                        context.OriginalMessage,
                        context.NormalizedMessage,
                        context.SemanticQuery);
                }

                var ragResponse = await _ragService.QueryAsync(ragQuery);

                if (ragResponse == null ||
                    !ragResponse.Success ||
                    string.IsNullOrWhiteSpace(ragResponse.Context))
                {
                    return null;
                }

                var filteredContext = RagContextPostProcessor.Filter(
                    ragResponse.Context,
                    context.NormalizedMessage,
                    context.SemanticQuery ?? string.Empty,
                    context.EffectiveIntent,
                    context.ExistingProfile,
                    maxChunks: 5);

                return string.IsNullOrWhiteSpace(filteredContext)
                    ? ragResponse.Context.Trim()
                    : filteredContext.Trim();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "RAG query failed. Continue without RAG. ConversationId={ConversationId}, Message={Message}",
                    context.ConversationId,
                    context.NormalizedMessage);

                return null;
            }
        }
        private static bool IsDeterministicIntentConfident(ParsedIntent intent)
        {
            if (intent == null)
                return false;

            if (intent.IsGreeting ||
                intent.IsOutOfScope ||
                intent.IsNoise ||
                intent.IsAck ||
                intent.IsOrderLookup)
            {
                return true;
            }

            if (intent.IsDirectProductLookup &&
                intent.MentionedProducts != null &&
                intent.MentionedProducts.Count > 0)
            {
                return true;
            }

            if (intent.IsDirectCompare)
            {
                return true;
            }

            if (intent.IsProductSearch)
            {
                return true;
            }

            if ((intent.ExcludedProducts != null && intent.ExcludedProducts.Count > 0) ||
                (intent.ExcludedBrands != null && intent.ExcludedBrands.Count > 0) ||
                (intent.ExcludedCategories != null && intent.ExcludedCategories.Count > 0))
            {
                return true;
            }

            if (intent.HasFreshConsultationSignal &&
                (
                    intent.TargetPrice.HasValue ||
                    intent.PriceMin.HasValue ||
                    intent.PriceMax.HasValue ||
                    !string.IsNullOrWhiteSpace(intent.Brand) ||
                    !string.IsNullOrWhiteSpace(intent.Category) ||
                    !string.IsNullOrWhiteSpace(intent.Target) ||
                    intent.ForWork ||
                    intent.ForSchool ||
                    intent.ForCity ||
                    intent.ForTour ||
                    intent.PrefersMaleStyle ||
                    intent.PrefersFemaleStyle ||
                    intent.WantsFuelSaving ||
                    intent.WantsLargeStorage ||
                    intent.WantsEasyControl ||
                    intent.NeedsLowSeat
                ))
            {
                return true;
            }
            if (intent.Action == ConversationAction.ChangeProduct ||
    string.Equals(intent.FollowUpType, "change_product", StringComparison.OrdinalIgnoreCase) ||
    intent.ExcludePreviousProducts)
            {
                return true;
            }
            return false;
        }
        private static bool LooksLikePurchaseDocumentQuestion(string message)
        {
            var text = NormalizeText(message);

            bool asksDocument =
                text.Contains("giay to") ||
                text.Contains("ho so") ||
                text.Contains("can gi") ||
                text.Contains("thu tuc");

            bool purchaseContext =
                text.Contains("mua xe") ||
                text.Contains("khi mua") ||
                text.Contains("dang ky xe") ||
                text.Contains("lay xe");

            return asksDocument && purchaseContext;
        }
        private static bool HasOrdinalReferenceText(string message)
        {
            var text = NormalizeText(message);

            return Regex.IsMatch(text, @"\b(xe|mau|con)\s*(thu\s*)?(1|2|3|4|5)\b", RegexOptions.IgnoreCase)
                || text.Contains("xe dau tien")
                || text.Contains("mau dau tien")
                || text.Contains("con dau tien")
                || text.Contains("xe thu nhat")
                || text.Contains("mau thu nhat")
                || text.Contains("con thu nhat")
                || text.Contains("xe thu hai")
                || text.Contains("mau thu hai")
                || text.Contains("con thu hai")
                || text.Contains("xe thu ba")
                || text.Contains("mau thu ba")
                || text.Contains("con thu ba")
                || text.Contains("xe thu tu")
                || text.Contains("mau thu tu")
                || text.Contains("con thu tu")
                || text.Contains("xe thu nam")
                || text.Contains("mau thu nam")
                || text.Contains("con thu nam");
        }
        private static bool ShouldUseRagForRecommendation(string message)
        {
            var text = NormalizeText(message);

            return text.Contains("tra gop") ||
                   text.Contains("bao hanh") ||
                   text.Contains("bao duong") ||
                   text.Contains("thu tuc") ||
                   text.Contains("giay to") ||
                   text.Contains("ho so") ||
                   text.Contains("chinh sach") ||
                   text.Contains("doi tra") ||
                   text.Contains("giao hang") ||
                   text.Contains("dat coc") ||
                   text.Contains("thanh toan");
        }
        private static bool IsPolicyIntent(ParsedIntent? intent)
        {
            if (intent == null)
                return false;

            return string.Equals(intent.IntentType, "rag_policy", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(intent.IntentType, "policy", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(intent.IntentType, "faq", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(intent.RouteFlow, ChatFlowType.RagPolicy, StringComparison.OrdinalIgnoreCase);
        }
        private static bool LooksLikeBudgetExpansionFollowUp(
     string message,
     CustomerPreferenceProfile? profile)
        {
            bool hasRecommendationListContext =
                profile?.HasActiveRecommendationContext == true ||
                profile?.CurrentRecommendedProducts?.Count > 0 ||
                profile?.LastRecommendedProducts?.Count > 0 ||
                profile?.BaseRecommendedProducts?.Count > 0;

            return hasRecommendationListContext && LooksLikeBudgetExpansionText(message);
        }
        private static bool LooksLikeOrdinalOnlyCompare(
     string message,
     CustomerPreferenceProfile? profile)
        {
            if (profile == null)
                return false;

            bool hasListContext =
                profile.CurrentRecommendedProducts?.Count >= 2 ||
                profile.LastRecommendedProducts?.Count >= 2 ||
                profile.BaseRecommendedProducts?.Count >= 2;

            if (!hasListContext)
                return false;

            var text = NormalizeText(message);

            bool hasCompareSignal =
                text.Contains("so sanh") ||
                text.Contains("so voi") ||
                text.Contains(" voi ") ||
                text.Contains(" va ");

            if (!hasCompareSignal)
                return false;

            var matches = Regex.Matches(
                text,
                @"\b(?:xe|mau|con)?\s*(?:thu\s*)?(?:1|2|3|4|5|nhat|hai|ba|tu|nam)\b",
                RegexOptions.IgnoreCase);

            var ordinalCount = matches
                .Cast<Match>()
                .Select(m => m.Value.Trim())
                .Where(x =>
                    x.Contains("1") || x.Contains("2") || x.Contains("3") || x.Contains("4") || x.Contains("5") ||
                    x.Contains("nhat") || x.Contains("hai") || x.Contains("ba") || x.Contains("tu") || x.Contains("nam"))
                .Count();

            bool hasFirstSpecial =
                text.Contains("xe dau tien") ||
                text.Contains("mau dau tien") ||
                text.Contains("con dau tien");

            if (hasFirstSpecial)
                ordinalCount++;

            return ordinalCount >= 2;
        }
        private static bool LooksLikeBudgetExpansionText(string message)
        {
            var text = NormalizeText(message);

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

            bool hasBudgetSignal =
                text.Contains("gia") ||
                text.Contains("ngan sach") ||
                text.Contains("tien") ||
                text.Contains("trieu") ||
                text.Contains("cung duoc") ||
                text.Contains("cung dc");

            return hasExpandSignal && hasBudgetSignal;
        }

        private static bool LooksLikeBudgetExpansionAmbiguousAfterCompare(
    string message,
    CustomerPreferenceProfile? profile)
        {
            var text = NormalizeText(message);

            bool userAlreadyChoseRecommendationPath =
    text.Contains("tu van") ||
    text.Contains("goi y") ||
    text.Contains("them mau") ||
    text.Contains("xe khac") ||
    text.Contains("mau khac") ||
    text.Contains("danh sach vua tu van") ||
    text.Contains("mau xe khac");

            if (userAlreadyChoseRecommendationPath)
                return false;

            return profile?.HasActiveCompareContext == true &&
                   profile.LastComparedProducts != null &&
                   profile.LastComparedProducts.Count >= 2 &&
                   LooksLikeBudgetExpansionText(message);
        }
        private static bool LooksLikeCompareFeatureFollowUp(
    string message,
    CustomerPreferenceProfile? profile)
        {
            if (profile?.HasActiveCompareContext != true ||
                profile.LastComparedProducts == null ||
                profile.LastComparedProducts.Count < 2)
            {
                return false;
            }

            var text = NormalizeText(message);

            return text == "ve gia" ||
                   text == "gia" ||
                   text.Contains("ve gia") ||
                   text.Contains("gia ca") ||
                   text.Contains("re hon") ||
                   text.Contains("dat hon") ||
                   text.Contains("do ben") ||
                   text.Contains("ben hon") ||
                   text.Contains("de di") ||
                   text.Contains("kieu dang") ||
                   text.Contains("di pho") ||
                   text.Contains("tiet kiem xang") ||
                   text.Contains("hop nu") ||
text.Contains("hop nu hon") ||
text.Contains("phu hop cho nu") ||
text.Contains("nu tinh") ||
text.Contains("hop nam") ||
text.Contains("hop nam hon") ||
text.Contains("dang mua hon") ||
text.Contains("chon 1") ||
text.Contains("chon mot") ||
text.Contains("chot xe") ||
text.Contains("chot mau") ||
                   text.Contains("cop");
        }

        private static string? DetectSimpleCompareFeature(string message)
        {
            var text = NormalizeText(message);

            if (text.Contains("gia") || text.Contains("re hon") || text.Contains("dat hon"))
                return "price";

            if (text.Contains("do ben") || text.Contains("ben hon"))
                return "durability";

            if (text.Contains("de di") || text.Contains("de dieu khien"))
                return "low_seat";

            if (text.Contains("kieu dang") || text.Contains("dep"))
                return "design_fit";

            if (text.Contains("di pho"))
                return "city_fit";

            if (text.Contains("tiet kiem xang"))
                return "fuel_saving";

            if (text.Contains("cop"))
                return "storage";
            if (text.Contains("hop nu") ||
    text.Contains("phu hop cho nu") ||
    text.Contains("nu tinh"))
                return "female_fit";

            if (text.Contains("hop nam") ||
                text.Contains("phu hop cho nam") ||
                text.Contains("nam tinh"))
                return "male_fit";

            if (text.Contains("dang mua") ||
                text.Contains("nen chon") ||
                text.Contains("chon 1") ||
                text.Contains("chon mot") ||
                text.Contains("chot xe") ||
                text.Contains("chot mau"))
                return "decision";
            return null;
        }
        private static bool LooksLikeInstallmentPolicyQuestion(string message)
        {
            var text = NormalizeText(message);

            return text.Contains("tra gop") &&
                   (
                       text.Contains("duoc khong") ||
                       text.Contains("co duoc") ||
                       text.Contains("sinh vien") ||
                       text.Contains("hoc sinh") ||
                       text.Contains("can gi") ||
                       text.Contains("thu tuc") ||
                       text.Contains("giay to")
                   );
        }
        private static bool LooksLikeUnknownBrand(string message, ParsedIntent? intent)
        {
            var text = NormalizeText(message);

            bool hasRecommend =
                text.Contains("tu van") ||
                text.Contains("goi y") ||
                text.Contains("nen mua") ||
                text.Contains("chon xe");

            if (!hasRecommend)
                return false;

            if (!text.Contains("xe"))
                return false;

            if (!string.IsNullOrWhiteSpace(intent?.Brand))
                return false;

            bool hasOtherSignal =
                intent?.TargetPrice.HasValue == true ||
                intent?.PriceMin.HasValue == true ||
                intent?.PriceMax.HasValue == true ||
                !string.IsNullOrWhiteSpace(intent?.Category) ||
                !string.IsNullOrWhiteSpace(intent?.Target);

            if (hasOtherSignal)
                return false;

            var ignoreWords = new HashSet<string>
    {
        "tu","van","goi","y","nen","mua","chon","xe"
    };

            var tokens = text.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                             .Where(x => x.Length >= 3)
                             .Where(x => !ignoreWords.Contains(x))
                             .ToList();

            return tokens.Count > 0;
        }
        private static void RecoverMultiCriteriaRecommendation(string message, ParsedIntent intent)
        {
            if (intent == null || string.IsNullOrWhiteSpace(message))
                return;

            var text = NormalizeText(message);

            bool hasVehicleSignal =
                text.Contains("xe ga") ||
                text.Contains("xe so") ||
                text.Contains("xe côn") ||
                text.Contains("xe con");

            bool hasBrandSignal =
                text.Contains("honda") ||
                text.Contains("yamaha") ||
                text.Contains("suzuki") ||
                text.Contains("sym") ||
                text.Contains("piaggio");

            bool hasTargetSignal =
                text.Contains("cho nu") ||
                text.Contains("cho nữ") ||
                text.Contains("cho nam") ||
                text.Contains("sinh vien") ||
                text.Contains("hoc sinh");

            bool hasPriceSignal =
                intent.PriceMin.HasValue ||
                intent.PriceMax.HasValue ||
                intent.TargetPrice.HasValue ||
                text.Contains("trieu") ||
                text.Contains("triệu") ||
                text.Contains("tr ") ||
                text.Contains("cu") ||
                text.Contains("củ");

            if (!(hasVehicleSignal && (hasBrandSignal || hasTargetSignal || hasPriceSignal)))
                return;

            intent.IntentType = "recommend";
            intent.RouteFlow = ChatFlowType.Recommendation;
            intent.IsOpenRecommendation = true;
            intent.IsFollowUp = false;
            intent.HasFreshConsultationSignal = true;
            intent.IsNoise = false;
            intent.IsOutOfScope = false;

            if (string.IsNullOrWhiteSpace(intent.Category))
            {
                if (text.Contains("xe ga"))
                    intent.Category = "xe ga";
                else if (text.Contains("xe so"))
                    intent.Category = "xe số";
                else if (text.Contains("xe con") || text.Contains("xe côn"))
                    intent.Category = "côn tay";
            }

            if (string.IsNullOrWhiteSpace(intent.Brand))
            {
                if (text.Contains("honda")) intent.Brand = "Honda";
                else if (text.Contains("yamaha")) intent.Brand = "Yamaha";
                else if (text.Contains("suzuki")) intent.Brand = "Suzuki";
                else if (text.Contains("sym")) intent.Brand = "SYM";
                else if (text.Contains("piaggio")) intent.Brand = "Piaggio";
            }

            if (text.Contains("cho nu") || text.Contains("cho nữ"))
            {
                intent.Target = "nữ";
                intent.PrefersFemaleStyle = true;
                intent.WantsEasyControl = true;
            }
        }
        private static bool ShouldAskScopeBeforeRetryAfterExclusion(ChatOrchestrationContext context)
        {
            if (context == null)
                return false;

            var text = NormalizeText(context.NormalizedMessage);

            bool isRetry =
                text.Contains("tu van lai") ||
                text.Contains("goi y lai") ||
                text.Contains("chon lai") ||
                text.Contains("loc lai") ||
                text.Contains("tim lai");

            if (!isRetry)
                return false;

            if (text.Contains("tu dau") ||
                text.Contains("reset") ||
                text.Contains("bo tieu chi cu") ||
                text.Contains("bo dieu kien cu"))
            {
                return false;
            }

            var profile = context.ExistingProfile;

            bool hasExclusion =
                context.EffectiveIntent?.ExcludedBrands?.Any() == true ||
                context.EffectiveIntent?.ExcludedProducts?.Any() == true ||
                context.EffectiveIntent?.ExcludedCategories?.Any() == true ||
                profile?.ExcludedBrands?.Any() == true ||
                profile?.ExcludedProducts?.Any() == true ||
                profile?.ExcludedCategories?.Any() == true;

            if (!hasExclusion)
                return false;

            bool hasCurrentList =
                profile?.CurrentRecommendedProducts?.Count >= 2 ||
                profile?.LastRecommendedProducts?.Count >= 2 ||
                profile?.BaseRecommendedProducts?.Count >= 2;

            return hasCurrentList;
        }
        private static bool ShouldCallSemanticParser(
    string normalizedMessage,
    ParsedIntent parsedIntent,
    CustomerPreferenceProfile? profile)
        {
            if (LooksLikeRelativeAlternativeRequest(normalizedMessage))
            {
                return false;
            }
            var text = NormalizeText(normalizedMessage);

            if ((text.Contains("tra gop") || text.Contains("gop")) &&
                (text.Contains("cmnd") || text.Contains("cccd") || text.Contains("can gi") || text.Contains("lai suat")))
            {
                return false;
            }
            if (LooksLikeGeneralPolicyQuestion(normalizedMessage) ||
    LooksLikeSimplePolicyQuestion(normalizedMessage) ||
    LooksLikeInformationalPolicyQuestion(normalizedMessage) ||
    LooksLikeWarrantyRepairQuestion(normalizedMessage) ||
    LooksLikeServicePolicyQuestion(normalizedMessage))
            {
                return false;
            }
            if (parsedIntent == null)
                return true;
            bool hasRecommendationContextForRanking =
    profile?.HasActiveRecommendationContext == true ||
    profile?.CurrentRecommendedProducts?.Count > 0 ||
    profile?.LastRecommendedProducts?.Count > 0 ||
    profile?.BaseRecommendedProducts?.Count > 0;

            if (parsedIntent.IsProductRankingQuery ||
                string.Equals(parsedIntent.FollowUpType, "rank_current_list", StringComparison.OrdinalIgnoreCase) ||
                (hasRecommendationContextForRanking && LooksLikeRankingFromCurrentRecommendationList(normalizedMessage)))
            {
                return false;
            }
            if (IsProductLookupIntent(parsedIntent))
                return false;

            if (IsDeterministicCompareIntent(parsedIntent, normalizedMessage))
                return false;
            if (IsProductLookupIntent(parsedIntent))
                return false;
            if (LooksLikeSimplePolicyQuestion(normalizedMessage))
                return false;
            // 1. Các intent deterministic rõ ràng: KHÔNG gọi LLM/Semantic.
            if (parsedIntent.IsGreeting ||
                parsedIntent.IsOutOfScope ||
                parsedIntent.IsOrderLookup ||
                parsedIntent.IsDirectCompare ||
                parsedIntent.IsDirectProductLookup ||
                parsedIntent.IsProductSearch ||
                parsedIntent.IsProductCountQuery ||
                parsedIntent.IsOpenRecommendation ||
                parsedIntent.HasFreshConsultationSignal ||
                string.Equals(parsedIntent.IntentType, "product_search", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(parsedIntent.IntentType, "recommend", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(parsedIntent.RouteFlow, ChatFlowType.ProductSearch, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(parsedIntent.RouteFlow, ChatFlowType.Recommendation, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            // 2. Câu có xe + giá/brand/category rõ thì cũng không cần LLM.
            bool hasVehicleCue = ContainsAny(normalizedMessage,
                "xe",
                "xe may",
                "xe ga",
                "tay ga",
                "xe so",
                "con tay",
                "mau xe");

            bool hasBudgetCue =
                parsedIntent.PriceMin.HasValue ||
                parsedIntent.PriceMax.HasValue ||
                parsedIntent.TargetPrice.HasValue ||
                Regex.IsMatch(normalizedMessage, @"\b\d+([.,]\d+)?\s*(trieu|tr|cu|chai)\b", RegexOptions.IgnoreCase) ||
                ContainsAny(normalizedMessage,
                    "khoang",
                    "tam",
                    "duoi",
                    "tren",
                    "toi da",
                    "khong qua");

            bool hasProductFilter =
                !string.IsNullOrWhiteSpace(parsedIntent.Brand) ||
                !string.IsNullOrWhiteSpace(parsedIntent.Category) ||
                !string.IsNullOrWhiteSpace(parsedIntent.Target);

            if (hasVehicleCue && (hasBudgetCue || hasProductFilter))
                return false;

            return true;
        }
        private static bool ContainsAny(string text, params string[] keywords)
        {
            if (string.IsNullOrWhiteSpace(text))
                return false;

            return keywords.Any(k => text.Contains(k, StringComparison.OrdinalIgnoreCase));
        }

        private static bool HasQuestionSignal(string text)
        {
            return ContainsAny(text,
                "khong", "ko", "k",
                "gi", "nao", "sao", "nhu nao", "the nao", "ra sao",
                "bao lau", "bao nhieu", "duoc khong", "co khong",
                "can gi", "gom gi", "gom nhung gi", "khac gi", "khac nhau",
                "tu van", "nen", "hop", "ky", "hop mau", "mau nao", "mau gi");
        }
        private static ParsedIntent? TryBuildOrdinalCompareIntent(
    string message,
    CustomerPreferenceProfile? profile)
        {
            var text = NormalizeText(message);

            if (!LooksLikeOrdinalCompareRequest(text))
                return null;

            var source =
                profile?.CurrentRecommendedProducts?.Count > 0 ? profile.CurrentRecommendedProducts :
                profile?.LastRecommendedProducts?.Count > 0 ? profile.LastRecommendedProducts :
                profile?.BaseRecommendedProducts?.Count > 0 ? profile.BaseRecommendedProducts :
                profile?.LastComparedProducts?.Count > 0 ? profile.LastComparedProducts :
                new List<string>();

            if (source.Count < 2)
                return null;

            var products = ResolveOrdinalCompareProducts(text, source);

            if (products.Count < 2)
                return null;

            return new ParsedIntent
            {
                IntentType = "compare",
                RouteFlow = ChatFlowType.Compare,
                IsFollowUp = true,
                FollowUpType = "compare",
                IsDirectCompare = true,
                MentionedProducts = products
            };
        }
        private static bool LooksLikeOrdinalCompareRequest(string text)
        {
            text = NormalizeText(text);

            bool hasCompareSignal =
                text.Contains("so sanh") ||
                text.Contains("so voi") ||
                text.Contains("doi chieu") ||
                text.Contains(" voi ") ||
                text.Contains(" va ");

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
                text.Contains("mau dau va mau cuoi") ||
                text.Contains("con dau voi con cuoi") ||
                text.Contains("con dau va con cuoi") ||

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
                text.Contains("ca ba");
        }

        private static List<string> ResolveOrdinalCompareProducts(string text, List<string> source)
        {
            var cleanSource = source
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (cleanSource.Count < 2)
                return new List<string>();

            if (text.Contains("tat ca") || text.Contains("ca 3") || text.Contains("ca ba"))
                return cleanSource
    .Where(x => !string.IsNullOrWhiteSpace(x))
    .Take(5)
    .ToList();

            if (text.Contains("2 xe dau") ||
                text.Contains("hai xe dau") ||
                text.Contains("2 mau dau") ||
                text.Contains("hai mau dau") ||
                text.Contains("2 xe tren") ||
                text.Contains("hai xe tren"))
            {
                return cleanSource.Take(2).ToList();
            }

            if ((text.Contains("xe dau") || text.Contains("mau dau") || text.Contains("dau tien")) &&
                (text.Contains("xe cuoi") || text.Contains("mau cuoi") || text.Contains("cuoi")))
            {
                return new List<string>
{
    cleanSource.First(),
    cleanSource.Last()
};
            }

            var indexes = ExtractOrdinalIndexes(text, cleanSource.Count);

            if (indexes.Count >= 2)
                return indexes.Select(i => cleanSource[i]).ToList();

            return cleanSource.Take(2).ToList();
        }
        private static bool LooksLikeOtherBrandQuestionText(string message)
        {
            var text = NormalizeText(message);

            return text.Contains("hang khac") ||
                   text.Contains("xe hang khac") ||
                   text.Contains("con hang khac") ||
                   text.Contains("mau hang khac") ||
                   text.Contains("hang nao khac") ||
                   text.Contains("co hang khac khong") ||
                   text.Contains("con hang nao khac khong") ||
                   text.Contains("con hang khac khong");
        }
        private static bool LooksLikeOtherBrandSearch(string message)
        {
            var text = NormalizeText(message);

            return text.Contains("hang khac") ||
                   text.Contains("xe hang khac") ||
                   text.Contains("con hang khac") ||
                   text.Contains("mau hang khac");
        }
        private static List<int> ExtractOrdinalIndexes(string text, int maxCount)
        {
            var result = new List<int>();

            void Add(int oneBased)
            {
                int index = oneBased - 1;
                if (index >= 0 && index < maxCount && !result.Contains(index))
                    result.Add(index);
            }

            foreach (System.Text.RegularExpressions.Match match in
                System.Text.RegularExpressions.Regex.Matches(
                    text,
                    @"\b(?:xe|mau|con)?\s*(?:thu|so)\s*(\d+)\b",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            {
                if (int.TryParse(match.Groups[1].Value, out var number))
                    Add(number);
            }

            if (text.Contains("thu nhat") || text.Contains("xe nhat") || text.Contains("mau nhat"))
                Add(1);

            if (text.Contains("thu hai") || text.Contains("xe hai") || text.Contains("mau hai"))
                Add(2);

            return result;
        }
        private static bool LooksLikeSoftRecommendationRefinement(string message)
        {
            var text = NormalizeText(message);

            return text.Contains("dep hon") ||
                   text.Contains("xe dep hon") ||
                   text.Contains("may khoe hon") ||
                   text.Contains("may khoe") ||
                   text.Contains("khoe hon") ||
                   text.Contains("manh hon") ||
                   text.Contains("boc hon") ||
                   text.Contains("em hon") ||
                   text.Contains("tiet kiem hon") ||
                   text.Contains("tiet kiem xang hon") ||
                   text.Contains("cop rong hon") ||
                   text.Contains("de di hon") ||
                   text.Contains("de chong chan hon") ||
                   text.Contains("cao cap hon") ||
                   text.Contains("xin hon");
        }
        private static bool LooksLikeLookupFollowUpByText(
    string message,
    CustomerPreferenceProfile? profile)
        {
            var text = NormalizeText(message);

            bool hasLookupContext =
                profile != null &&
                (
                    !string.IsNullOrWhiteSpace(profile.LastLookupProductName) ||
                    !string.IsNullOrWhiteSpace(profile.LastResolvedProductName) ||
                    profile.LastLookupProductId.HasValue
                );

            if (!hasLookupContext)
                return false;

            return text.Contains("xe nay gia bao nhieu") ||
                   text.Contains("gia bao nhieu") ||
                   text.Contains("bao nhieu tien") ||
                   text.Contains("con hang khong") ||
                   text.Contains("con hang ko") ||
                   text.Contains("con khong") ||
                   text.Contains("con ko") ||
                   text.Contains("ton kho") ||
                   text.Contains("mau gi") ||
                   text.Contains("mau nao") ||
                   text.Contains("hang gi") ||
                   text.Contains("hop voi ai") ||
text.Contains("phu hop voi ai") ||
text.Contains("danh cho ai") ||
text.Contains("ai nen mua") ||
text.Contains("ai nen di") ||
                   text.Contains("hang nao") ||
                   text.Contains("loai gi") ||
                   text.Contains("dong gi") ||
                   text.Contains("bao nhieu cc") ||
                   text.Contains("phan khoi");
        }

        private static string InferLookupFieldFromText(string message)
        {
            var text = NormalizeText(message);

            if (text.Contains("gia") || text.Contains("bao nhieu tien"))
                return "price";

            if (text.Contains("con hang") ||
                text.Contains("con khong") ||
                text.Contains("con ko") ||
                text.Contains("ton kho"))
                return "stock";

            if (text.Contains("mau"))
                return "color";

            if (text.Contains("hang"))
                return "brand";

            if (text.Contains("loai") || text.Contains("dong"))
                return "category";

            if (text.Contains("cc") || text.Contains("phan khoi"))
                return "cc";
            if (text.Contains("hop voi ai") ||
    text.Contains("phu hop voi ai") ||
    text.Contains("danh cho ai") ||
    text.Contains("ai nen mua") ||
    text.Contains("ai nen di"))
                return "suitability";
            return "detail";
        }
        private static bool LooksLikeCatalogInventoryQuestion(string message)
        {
            var text = NormalizeText(message);

            return text.Contains("shop co cac hang nao") ||
                   text.Contains("shop co nhung hang nao") ||
                   text.Contains("co cac hang nao") ||
                   text.Contains("co nhung hang nao") ||
                   text.Contains("cac hang xe") ||
                   text.Contains("nhung hang xe") ||
                   text.Contains("danh sach hang") ||
                   text.Contains("liet ke hang") ||
                   text.Contains("shop ban hang nao") ||
                   text.Contains("ben minh ban hang nao") ||
                   text.Contains("cua hang co hang nao") ||
                   text.Contains("xe so cua shop") ||
                   text.Contains("xe ga cua shop") ||
                   text.Contains("xe tay ga cua shop") ||
                   text.Contains("xe con tay cua shop");
        }
        private static bool LooksLikeWarrantyRepairQuestion(string? message)
        {
            var text = NormalizeText(message);

            return text.Contains("bao hanh") ||
                   text.Contains("bi hong") ||
                   text.Contains("hong xe") ||
                   text.Contains("xe hong") ||
                   text.Contains("loi xe") ||
                   text.Contains("sua chua") ||
                   text.Contains("bao duong");
        }
        private static bool LooksLikeGeneralPolicyQuestion(string message)
        {
            var text = NormalizeText(message);

            if (string.IsNullOrWhiteSpace(text))
                return false;

            bool hasPolicyKeyword =
                text.Contains("bao hanh") ||
                text.Contains("bao duong") ||
                text.Contains("tra gop") ||
                text.Contains("gop") ||
                text.Contains("lai suat") ||
                text.Contains("tra truoc") ||
                text.Contains("cmnd") ||
                text.Contains("cccd") ||
                text.Contains("giay to") ||
                text.Contains("ho so") ||
                text.Contains("thu tuc") ||
                text.Contains("doi xe") ||
                text.Contains("doi tra") ||
                text.Contains("hoan tien") ||
                text.Contains("lai thu") ||
                text.Contains("test ride") ||
                text.Contains("giao hang") ||
                text.Contains("van chuyen") ||
                text.Contains("dat coc") ||
                text.Contains("thanh toan");

            bool asksInfo =
    text.Contains("ra sao") ||
    text.Contains("nhu nao") ||
    text.Contains("the nao") ||
    text.Contains("sao") ||
    text.Contains("gi") ||
    text.Contains("can gi") ||
    text.Contains("co khong") ||
    text.Contains("khong") ||
    text.Contains("duoc khong") ||
    text.Contains("bao lau") ||
    text.Contains("may thang") ||
    text.Contains("lai suat") ||
    text.Contains("chinh sach") ||
    text.Contains("cmnd") ||
    text.Contains("cccd");

            return hasPolicyKeyword && asksInfo;
        }
        private static bool IsTerminalCatalogIntent(ParsedIntent? intent)
        {
            if (intent == null)
                return false;

            return intent.IsProductSearch ||
                   intent.IsProductCountQuery ||
                   intent.IsDirectProductLookup ||
                   string.Equals(intent.IntentType, "product_search", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(intent.IntentType, "product_lookup", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(intent.RouteFlow, ChatFlowType.ProductSearch, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(intent.RouteFlow, ChatFlowType.ProductLookup, StringComparison.OrdinalIgnoreCase);
        }
        private static bool LooksLikeServicePolicyQuestion(string message)
        {
            var text = NormalizeText(message);

            return text.Contains("lai thu") ||
                   text.Contains("thu xe") ||
                   text.Contains("test ride") ||
                   text.Contains("chay thu") ||
                   text.Contains("xem xe truc tiep") ||
                   text.Contains("showroom");
        }
        private static bool LooksLikeShopBrandInventoryQuestion(string message)
        {
            var text = NormalizeText(message);

            return text.Contains("shop co hang nao") ||
                   text.Contains("shop co nhung hang nao") ||
                   text.Contains("shop co hang gi") ||
                   text.Contains("cua hang co hang nao") ||
                   text.Contains("cua hang co nhung hang nao") ||
                   text.Contains("ben minh co hang nao") ||
                   text.Contains("ben shop co hang nao") ||
                   text.Contains("co hang nao") ||
                   text.Contains("co nhung hang nao") ||
                   text.Contains("cac hang xe") ||
                   text.Contains("nhung hang xe") ||
                   text.Contains("danh sach hang") ||
                   text.Contains("liet ke hang");
        }
        private static bool LooksLikeOtherBrandSearch(string message, CustomerPreferenceProfile? profile)
        {
            var text = NormalizeText(message);

            bool hasOtherBrandText =
                text.Contains("hang khac") ||
                text.Contains("xe hang khac") ||
                text.Contains("con hang khac");

            if (!hasOtherBrandText)
                return false;

            return profile?.HasActiveRecommendationContext == true ||
                   profile?.LastRecommendedProducts?.Count > 0 ||
                   profile?.CurrentRecommendedProducts?.Count > 0 ||
                   profile?.BaseRecommendedProducts?.Count > 0;
        }
        private static bool LooksLikePickBestFromRecommendation(string message, CustomerPreferenceProfile? profile)
        {
            var text = NormalizeText(message);

            bool hasRecommendationContext =
                profile?.HasActiveRecommendationContext == true ||
                profile?.LastRecommendedProducts?.Count > 0 ||
                profile?.CurrentRecommendedProducts?.Count > 0 ||
                profile?.BaseRecommendedProducts?.Count > 0;

            if (!hasRecommendationContext)
                return false;

            return text.Contains("xe nao tot nhat") ||
                   text.Contains("mau nao tot nhat") ||
                   text.Contains("con nao tot nhat") ||
                   text.Contains("xe nao dep nhat") ||
                   text.Contains("mau nao dep nhat") ||
                   text.Contains("con nao dep nhat") ||
                   text.Contains("xe nao dang mua nhat") ||
                   text.Contains("mau nao dang mua nhat") ||
                   text.Contains("nen chon xe nao") ||
                   text.Contains("nen mua xe nao") ||
                   text.Contains("chon xe nao");
        }
        private static bool LooksLikeExplicitCompareText(string message)
        {
            var text = NormalizeText(message);

            return text.Contains("so sanh") ||
                   text.Contains("so voi") ||
                   text.Contains("khac nhau") ||
                   text.Contains("xe nao") ||
                   text.Contains("mau nao") ||
                   text.Contains("con nao") ||
                   text.Contains("dep hon") ||
                   text.Contains("tot hon") ||
                   text.Contains("on hon") ||
                   text.Contains("re hon") ||
                   text.Contains("tiet kiem hon") ||
                   text.Contains("tiet kiem xang") ||
                   text.Contains("manh hon") ||
                   text.Contains("de di hon");
        }
        private static bool LooksLikeStockRankingQuestion(string message)
        {
            var text = NormalizeText(message);

            return text.Contains("xe nao con nhieu hang") ||
                   text.Contains("mau nao con nhieu hang") ||
                   text.Contains("xe nao ton kho nhieu") ||
                   text.Contains("mau nao ton kho nhieu") ||
                   text.Contains("con nhieu hang nhat") ||
                   text.Contains("ton kho nhieu nhat");
        }
        private static bool LooksLikeRankingFromCurrentRecommendationList(string message)
        {
            var text = NormalizeText(message);

            return
                text.Contains("re nhat") ||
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
                text.Contains("xe nao may khoe") ||
                text.Contains("xe nao khoe") ||

                text.Contains("phu hop nhat") ||
                text.Contains("hop nhat") ||
                text.Contains("chon mau phu hop") ||
                text.Contains("chon xe phu hop") ||
                text.Contains("xe nao may khoe") ||
text.Contains("mau nao may khoe") ||
text.Contains("con nao may khoe") ||
text.Contains("xe nao dong co khoe") ||
text.Contains("may khoe nhat") ||
text.Contains("dong co khoe nhat") ||
text.Contains("manh nhat") ||
text.Contains("boc nhat") ;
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
        private static bool LooksLikeRecommendationListCompareRequest(
    string message,
    CustomerPreferenceProfile? profile)
        {
            var text = NormalizeText(message);

            bool hasRecommendationList =
                profile?.CurrentRecommendedProducts?.Count > 0 ||
                profile?.LastRecommendedProducts?.Count > 0 ||
                profile?.BaseRecommendedProducts?.Count > 0;

            if (!hasRecommendationList)
                return false;

            bool hasCompareWord =
                text.Contains("so sanh") ||
                text.Contains("khac nhau") ||
                text.Contains("uu nhuoc") ||
                text.Contains("nhuoc diem");

            bool hasListReference =
                text.Contains("cac xe tren") ||
                text.Contains("may xe nay") ||
                text.Contains("cac mau tren") ||
                text.Contains("nhung xe tren") ||
                text.Contains("nhung mau tren") ||
                text.Contains("cac xe nay") ||
                text.Contains("may mau nay") ||
                text.Contains("danh sach tren");

            return hasCompareWord && hasListReference;
        }
        private static bool LooksLikeRelativeAlternativeRequest(string message)
        {
            var text = NormalizeText(message);

            bool asksOther =
                ContainsAny(text,
                    "con xe nao",
                    "co xe nao",
                    "con mau nao",
                    "co mau nao",
                    "mau khac",
                    "xe khac",
                    "con khac",
                    "lua chon khac",
                    "phuong an khac");

            bool asksCheaper =
                ContainsAny(text,
                    "re hon",
                    "gia mem hon",
                    "mem hon",
                    "gia thap hon",
                    "thap hon",
                    "it tien hon",
                    "tiet kiem hon")
                || Regex.IsMatch(text, @"r.\s*hon", RegexOptions.IgnoreCase);

            bool asksMoreExpensive =
                ContainsAny(text,
                    "dat hon",
                    "cao hon",
                    "gia cao hon",
                    "nhinh hon",
                    "xịn hon",
                    "xin hon",
                    "tot hon chut",
                    "nang cap hon");

            return asksOther && (asksCheaper || asksMoreExpensive);
        }
        private static bool LooksLikeCompareChoiceQuestion(string message)
        {
            var text = NormalizeText(message);

            return text.Contains("xe nao dep hon") ||
                   text.Contains("mau nao dep hon") ||
                   text.Contains("con nao dep hon") ||
                   text.Contains("cai nao dep hon") ||
                   text.Contains("xe nao tot hon") ||
                   text.Contains("mau nao tot hon") ||
                   text.Contains("xe nao on hon") ||
                   text.Contains("mau nao on hon") ||
                   text.Contains("xe nao manh hon") ||
                   text.Contains("mau nao manh hon") ||
                   text.Contains("xe nao de di hon") ||
                   text.Contains("mau nao de di hon");
        }
    }
}
