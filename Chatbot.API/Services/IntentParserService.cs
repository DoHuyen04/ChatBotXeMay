using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Chatbot.API.Helpers;
using Chatbot.API.Models.Intent;
using Chatbot.API.Services.Interfaces;
using static Chatbot.API.Models.Intent.ParsedIntent;

namespace Chatbot.API.Services
{
    public class IntentParserService : IIntentParserService
    {
        private readonly IProductNameResolverService _productNameResolver;

        public IntentParserService(IProductNameResolverService productNameResolver)
        {
            _productNameResolver = productNameResolver;
        }
        private static readonly Dictionary<string, string> ProductAliasMap = new(StringComparer.OrdinalIgnoreCase)
        {
            ["vision"] = "Honda Vision",
            ["honda vision"] = "Honda Vision",
            ["air blade"] = "Honda Air Blade",
            ["ab"] = "Honda Air Blade",
            ["honda air blade"] = "Honda Air Blade",
            ["freego"] = "Yamaha Freego",
            ["yamaha freego"] = "Yamaha Freego",
            ["latte"] = "Yamaha Latte",
            ["yamaha latte"] = "Yamaha Latte",
            ["grande"] = "Yamaha Grande",
            ["yamaha grande"] = "Yamaha Grande",
            ["zip"] = "Piaggio Zip 100",
            ["zip 100"] = "Piaggio Zip 100",
            ["piaggio zip"] = "Piaggio Zip 100",
            ["piaggio zip 100"] = "Piaggio Zip 100",
            ["vespa primavera"] = "Piaggio Vespa Primavera",
            ["primavera"] = "Piaggio Vespa Primavera",
            ["piaggio primavera"] = "Piaggio Vespa Primavera",
            ["piaggio vespa primavera"] = "Piaggio Vespa Primavera",
            ["future"] = "Honda Future",
            ["honda future"] = "Honda Future",
            ["wave"] = "Honda Wave",
            ["honda wave"] = "Honda Wave",
            ["sirius"] = "Yamaha Sirius",
            ["yamaha sirius"] = "Yamaha Sirius",
            ["address"] = "Suzuki Address 110",
            ["address 110"] = "Suzuki Address 110",
            ["suzuki address"] = "Suzuki Address 110",
            ["suzuki address 110"] = "Suzuki Address 110",
            ["impulse"] = "Suzuki Impulse 125",
            ["impulse 125"] = "Suzuki Impulse 125",
            ["suzuki impulse"] = "Suzuki Impulse 125",
            ["suzuki impulse 125"] = "Suzuki Impulse 125",
            ["janus"] = "Yamaha Janus",
            ["yamaha janus"] = "Yamaha Janus",
            ["lead"] = "Honda Lead",
            ["honda lead"] = "Honda Lead",
            ["vario"] = "Honda Vario",
            ["honda vario"] = "Honda Vario",
            ["winner"] = "Honda Winner X",
            ["winner x"] = "Honda Winner X",
            ["honda winner"] = "Honda Winner X",
            ["honda winner x"] = "Honda Winner X",
            ["exciter"] = "Yamaha Exciter",
            ["yamaha exciter"] = "Yamaha Exciter",
            ["pcx"] = "Honda PCX",
            ["honda pcx"] = "Honda PCX",
            ["sh"] = "Honda SH 150i",
            ["sh 150i"] = "Honda SH 150i",
            ["honda sh"] = "Honda SH 150i",
            ["honda sh 150i"] = "Honda SH 150i",
            ["shark"] = "SYM Shark Mini",
            ["shark mini"] = "SYM Shark Mini",
            ["sym shark"] = "SYM Shark Mini",
            ["sym shark mini"] = "SYM Shark Mini",
            ["husky"] = "SYM Husky",
            ["sym husky"] = "SYM Husky",
            ["attila"] = "SYM Attila Venus",
            ["attila venus"] = "SYM Attila Venus",
            ["sym attila"] = "SYM Attila Venus",
            ["sym attila venus"] = "SYM Attila Venus",
            ["vison"] = "Honda Vision",
            ["vission"] = "Honda Vision",
            ["visison"] = "Honda Vision",

            ["visoin"] = "Honda Vision",
            ["airblade"] = "Honda Air Blade"
        };

        private static readonly string[] KnownProducts = ProductAliasMap.Keys
            .OrderByDescending(x => x.Length)
            .ToArray();

        private static readonly string[] KnownBrands = { "Honda", "Yamaha", "Suzuki", "SYM", "Piaggio" };

        public async Task<ParsedIntent> ParseAsync(string message)
        {
            var result = new ParsedIntent
            {
                RawMessage = message ?? string.Empty,
                OriginalMessage = message ?? string.Empty
            };

            if (string.IsNullOrWhiteSpace(message))
                return result;

            var text = Normalize(message);
            ParseExcludedCategory(text, result);
            ParseExcludedBrand(text, result);

            ParseCategory(text, result);
            ParseBrand(text, result);

            ParseTarget(text, result);
            ParseUseCases(text, result);
            ParsePreferenceFeatures(text, result);
            ParseHeightAndSeat(text, result);
            ParseStyles(text, result);
            await ParseMentionedProductsAsync(text, result);
            ApplyProductMentionSafety(text, result);
            ParseExcludedProducts(text, result);
            ParseComparisonFeature(text, result);
            ParseProductCountSignals(text, result);
            ParseProductRankingSignals(text, result);

            ResolveBrandAndCategoryConflicts(result);
            RecommendationConstraintExtractor.Apply(text, result);
            ParseRecommendationContextSignals(text, result);

            ParseGreeting(text, result);
            ParseAck(text, result);
            ParseOutOfScope(text, result);
            ParseNoise(text, result);

            if (result.IsOutOfScope || result.IsNoise || result.IsAck)
                return result;

            ParseOrderLookup(text, result);
            ParseLookupSignals(text, result);
            if (LooksLikeRecommendationRetryRequest(text))
            {
                result.IntentType = "refine";
                result.IsFollowUp = true;
                result.FollowUpType = "rerank_previous_list";
                result.RouteFlow = ChatFlowType.Refinement;
                result.KeepConstraints = true;
                result.ExcludePreviousProducts = true;
                result.HasNarrowRefinementSignal = true;
                result.HasDeterministicProductIntent = true;
                return result;
            }

            if (LooksLikeRestartRecommendationRequest(text))
            {
                result.IntentType = "followup";
                result.IsFollowUp = true;
                result.FollowUpType = "restart_recommendation";
                result.RouteFlow = ChatFlowType.Recommendation;
                result.KeepConstraints = false;
                result.ExcludePreviousProducts = false;
                result.HasDeterministicProductIntent = true;
                return result;
            }
            if (LooksLikeOrdinalCompareIntent(text))
            {
                result.IntentType = "compare";
                result.RouteFlow = ChatFlowType.Compare;
                result.IsDirectCompare = true;
                result.IsFollowUp = true;
                result.FollowUpType = "compare";
                result.HasDeterministicProductIntent = true;

                result.IsProductSearch = false;
                result.IsDirectProductLookup = false;
                result.IsOpenRecommendation = false;
                result.LookupField = null;
                result.LookupTargetType = null;

                return result;
            }
            ParsePolicyServiceSignals(text, result);
            if (TryBuildSimpleRefinementIntent(text, result))
            {
                Console.WriteLine(
                    $"[INTENT PARSER FAST] Text={text} | IntentType={result.IntentType} | RouteFlow={result.RouteFlow} | FollowUpType={result.FollowUpType} | " +
                    $"ExcludedBrands={string.Join(",", result.ExcludedBrands)} | " +
                    $"WantsFuelSaving={result.WantsFuelSaving} | WantsLargeStorage={result.WantsLargeStorage} | Styles={string.Join(",", result.RequestedStyles)}");

                return result;
            }
            ParseIntentType(text, result);
            ParseFollowUp(text, result);
            ParseRouteFlow(text, result);
            Console.WriteLine(
    $"[INTENT PARSER] Text={text} | IntentType={result.IntentType} | RouteFlow={result.RouteFlow} | FollowUpType={result.FollowUpType} | " +
    $"ExcludedBrands={string.Join(",", result.ExcludedBrands)} | " +
    $"ExcludedProducts={string.Join(",", result.ExcludedProducts)} | " +
    $"ExcludedCategories={string.Join(",", result.ExcludedCategories)} | " +
    $"MentionedProducts={string.Join(",", result.MentionedProducts)}");
            return result;
        }

        private static void ParseGreeting(string text, ParsedIntent result)
        {
            if (string.IsNullOrWhiteSpace(text))
                return;

            var trimmed = text.Trim();

            if (MatchesWholeText(trimmed,
                "hello",
                "hi",
                "alo",
                "chao",
                "xin chao",
                "chao shop",
                "xin chao shop",
                "shop oi",
                "ad oi",
                "chao ad",
                "xin chao ad"))
            {
                result.IsGreeting = true;
                return;
            }

            bool startsWithGreeting =
                trimmed.StartsWith("chao ") ||
                trimmed.StartsWith("xin chao ") ||
                trimmed.StartsWith("hello ") ||
                trimmed.StartsWith("hi ") ||
                trimmed.StartsWith("alo ");

            bool hasBusinessIntent =
                ContainsAny(trimmed,
                    "gia",
                    "bao nhieu",
                    "tu van",
                    "goi y",
                    "xe",
                    "con hang",
                    "ton kho",
                    "don hang",
                    "ma don",
                    "tra don",
                    "so sanh");

            if (startsWithGreeting && !hasBusinessIntent)
            {
                result.IsGreeting = true;
            }
        }

        private static void ParseRecommendationContextSignals(string text, ParsedIntent result)
        {
            bool hasBudgetSignal =
                result.PriceMin.HasValue ||
                result.PriceMax.HasValue ||
                result.TargetPrice.HasValue ||
                LooksLikeBudgetFragment(text);

            bool hasUseCaseSignal =
                !string.IsNullOrWhiteSpace(result.Target) ||
                result.ForSchool ||
                result.ForWork ||
                result.ForCity ||
                result.ForTour;

            bool hasHardConstraintSignal =
     !string.IsNullOrWhiteSpace(result.Brand) ||
     !string.IsNullOrWhiteSpace(result.Category) ||
     result.ExcludedBrands.Any() ||
     result.ExcludedCategories.Any() ||
     result.ExcludedProducts.Any();

            bool hasStrongPreferenceSignal =
                result.WantsLargeStorage ||
                result.WantsFuelSaving ||
                result.NeedsLowSeat ||
                result.WantsEasyControl ||
                result.RequestedStyles.Any();

            bool looksStandaloneFresh =
                text.StartsWith("tu van") ||
                text.StartsWith("goi y") ||
                text.StartsWith("chon ") ||
                text.StartsWith("xe ") ||
                text.StartsWith("mau ") ||
                text.StartsWith("cho minh ") ||
                text.StartsWith("minh can ") ||
                text.StartsWith("toi muon ") ||
                text.StartsWith("cho nu ") ||
                text.StartsWith("cho nam ") ||
                text.StartsWith("tim xe ") ||
                text.StartsWith("can xe ");

            bool looksExpandFollowUp =
                text.StartsWith("neu ") ||
                text.StartsWith("uu tien ") ||
                text.StartsWith("chi ") ||
                text.StartsWith("bo ") ||
                text.StartsWith("khong thich ") ||
                text.StartsWith("khong muon ") ||
                text.StartsWith("chi lay ") ||
                text.StartsWith("xe ga ") ||
                text.StartsWith("xe so ") ||
                text.StartsWith("con tay ") ||
                text.StartsWith("quanh ") ||
                text.StartsWith("tam ") ||
                text.StartsWith("khoang ") ||
                text.StartsWith("doi sang ") ||
                text.StartsWith("con ");

            bool looksNarrowFollowUp =
                ContainsAny(text,
                    "hon",
                    "nao hon",
                    "tot hon",
                    "hop hon",
                    "rong hon",
                    "thap hon",
                    "em hon",
                    "gon hon",
                    "nhe hon",
                    "thi sao",
                    "trong nhom nay",
                    "trong may mau nay",
                    "mau nao");

            if (looksStandaloneFresh && (hasUseCaseSignal || hasBudgetSignal || hasHardConstraintSignal || hasStrongPreferenceSignal))
            {
                result.HasFreshConsultationSignal = true;
                result.RecommendationContextActionHint = "fresh";
                return;
            }

            if (looksExpandFollowUp && (hasBudgetSignal || hasHardConstraintSignal || hasStrongPreferenceSignal))
            {
                result.HasExpandRecommendationSignal = true;
                result.RecommendationContextActionHint = "expand";
                return;
            }

            if (looksNarrowFollowUp && (result.ComparisonFeature != null || hasStrongPreferenceSignal || result.MentionedProducts.Count <= 1))
            {
                result.HasNarrowRefinementSignal = true;
                result.RecommendationContextActionHint = "narrow";
            }
        }

        private static void ParseOutOfScope(string text, ParsedIntent result)
        {
            if (ContainsAny(text,
                    "don nay",
                    "don do",
                    "ma nay",
                    "ma do",
                    "don hang",
                    "ma don",
                    "thanh toan chua",
                    "da thanh toan",
                    "giao chua",
                    "trang thai"))
            {
                return;
            }

            if (ContainsAny(text,
    "vespa",
    "primavera",
    "piaggio",
    "cho xem",
    "xem",
    "mo ta",
    "m ta",
    "m? t",
    "thong tin",
    "chi tiet",
    "review") ||
    result.MentionedProducts.Any())
            {
                return;
            }
            if (ContainsAny(text,
    "khong thich xe may",
    "khong muon xe may",
    "khong can xe may",
    "khong mua xe may"))
            {
                result.IsOutOfScope = true;
                result.IntentType = "out_of_scope";
                result.RouteFlow = ChatFlowType.OutOfScope;
                return;
            }
            if (ContainsAny(text,
    "xe dien",
    "xe dap",
    "xe dap dien",
    "o to",
    "oto",
    "o tu",
    "xe hoi",
    "xe bon banh",
    "co o to",
    "co oto",
    "co o tu",
    "co xe hoi",
    "shop co o to",
    "shop co oto",
    "shop co o tu",
    "cua hang co o to",
    "cua hang co oto",
    "cua hang co o tu",
    "co o to khong",
    "co oto khong",
    "co o tu khong",
    "shop co o tu khong",
    "cua hang co o tu khong"))
            {
                result.IsOutOfScope = true;
                result.IntentType = "out_of_scope";
                result.RouteFlow = ChatFlowType.OutOfScope;
                return;
            }
            if (ContainsAny(text, "xe bay", "may bay", "oto bay", "o to bay"))
            {
                result.IsOutOfScope = true;
                result.IntentType = "out_of_scope";
                result.RouteFlow = ChatFlowType.OutOfScope;
                return;
            }
            if (text.Contains("mau khac") ||
    text.Contains("xe khac") ||
    text.Contains("khac di") ||
    text.Contains("doi mau") ||
    text.Contains("goi y khac"))
            {
                return;
            }
            if (ContainsAny(text,
    "xe bay",
    "oto bay",
    "ô tô bay",
    "may bay",
    "máy bay"))
            {
                result.IsOutOfScope = true;
                result.IntentType = "out_of_scope";
                result.RouteFlow = ChatFlowType.OutOfScope;
                return;
            }
            bool hasMotorbikeSignal =
                result.MentionedProducts.Any()
                || result.ExcludedProducts.Any()
|| result.ExcludedBrands.Any()
|| result.ExcludedCategories.Any()
                || !string.IsNullOrWhiteSpace(result.Brand)
                || !string.IsNullOrWhiteSpace(result.Category)
                || !string.IsNullOrWhiteSpace(result.Target)
                || result.PriceMin.HasValue
                || result.PriceMax.HasValue
                || result.TargetPrice.HasValue
                || result.ForSchool
                || result.ForWork
                || result.ForCity
                || result.ForTour
                || result.WantsEasyControl
                || result.WantsFuelSaving
                || result.WantsLargeStorage
                || result.NeedsLowSeat
                || result.RequestedStyles.Count > 0
                || ContainsAny(text,
                    "xe",
                    "xe may",
                    "xe ga",
                    "xe so",
                    "con tay",
                    "tu van",
                    "goi y",
                    "phu hop",
                    "nen mua",
                    "gia",
                    "bao nhieu",
                    "ton kho",
                    "con hang",
                    "don hang",
                    "ma don",
                    "tra don",
                    "kiem tra don",
                    "mo ta",
"mo ta xe",
"review",
"chi tiet",
"thong tin xe",
"cho xem",
"xem xe",
"vespa",
"primavera");

            if (hasMotorbikeSignal)
                return;

            if (ContainsAny(text,
     "thoi tiet",
     "thoi su",
     "bitcoin",
     "crypto",
     "chung khoan",
     "co phieu",
     "bong da",
     "the thao",
     "lap trinh",
     "viet code",
     "code java",
     "code python",
     "toan",
     "ly",
     "hoa",
     "phim",
     "game",
     "tu vi",
     "tinh yeu"))
            {
                result.IsOutOfScope = true;
                result.IntentType = "out_of_scope";
                result.RouteFlow = ChatFlowType.OutOfScope;
                return;
            }
        }

        private static void ParseOrderLookup(string text, ParsedIntent result)
        {
            if (ContainsAny(text,
                    "don hang",
                    "ma don",
                    "kiem tra don",
                    "tra don",
                    "tinh trang don",
                    "don cua toi"))
            {
                result.IsOrderLookup = true;
                result.LookupTargetType = "order";
                result.IntentType = "order_lookup";
                result.HasDeterministicProductIntent = false;
            }
        }

        private static void ParseLookupSignals(string text, ParsedIntent result)
        {
            if (LooksLikePickBestRequest(text))
            {
                result.IntentType = "followup";
                result.RouteFlow = ChatFlowType.RecommendationFollowUp;
                result.IsFollowUp = true;
                result.FollowUpType = "pick_best";
                result.HasDeterministicProductIntent = true;

                result.IsDirectProductLookup = false;
                result.LookupField = null;
                result.LookupTargetType = null;
                result.IsProductSearch = false;
                result.IsOpenRecommendation = false;
                result.IsOutOfScope = false;
                result.IsNoise = false;
                return;
            }
            if (LooksLikeCategoryCatalogQuestion(text, result))
            {
                result.IntentType = "product_search";
                result.RouteFlow = ChatFlowType.ProductSearch;
                result.IsProductSearch = true;

                result.IsDirectProductLookup = false;
                result.LookupTargetType = null;
                result.LookupField = null;
                result.IsFollowUp = false;
                result.FollowUpType = null;

                result.HasDeterministicProductIntent = true;
                return;
            }
            if (LooksLikeBrandInventoryQuestion(text))
            {
                result.IntentType = "product_search";
                result.RouteFlow = ChatFlowType.ProductSearch;
                result.IsProductSearch = true;
                result.IsDirectProductLookup = false;
                result.LookupTargetType = null;
                result.LookupField = null;
                result.FollowUpType = null;
                result.IsFollowUp = false;
                return;
            }

            if (result.IsProductCountQuery || result.IsProductSearch)
            {
                result.IsDirectProductLookup = false;
                result.LookupTargetType = null;
                result.LookupField = null;
                return;
            }
            var followUpLookupField = InferProductAttributeLookupField(text);

            if (!string.IsNullOrWhiteSpace(followUpLookupField) &&
                (HasProductReferencePronoun(text) || text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length <= 5))
            {
                result.IsDirectProductLookup = true;
                result.LookupTargetType = "product";
                result.LookupField = followUpLookupField;
                result.IntentType = "product_lookup";
                result.IsFollowUp = true;
                result.FollowUpType = "lookup_followup";
                result.HasDeterministicProductIntent = true;
                return;
            }
            if (LooksLikeExplicitProductListRequest(text))
            {
                result.IsDirectProductLookup = false;
                result.LookupTargetType = null;
                result.LookupField = null;
                result.MentionedProducts.Clear();

                result.IntentType = "product_search";
                result.IsProductSearch = true;
                result.HasDeterministicProductIntent = true;
                return;
            }

            bool hasMentionedProduct = result.MentionedProducts.Count >= 1;

            bool hasRecommendationCue = ContainsAny(text,
                "tu van",
                "goi y",
                "phu hop",
                "nen mua",
                "xe nao",
                "chon xe",
                "mua xe");

            bool hasCompareCue = ContainsAny(text,
                "so sanh",
                "so voi",
                "khac nhau",
                "uu nhuoc",
                "tot hon",
                "hop hon",
                "re hon",
                "dat hon",
                "rong hon",
                "thap hon");

            if (hasCompareCue)
                return;

            if (hasRecommendationCue && hasMentionedProduct)
            {
                result.IsDirectProductLookup = true;
                result.LookupTargetType = "product";
                result.LookupField = "detail";
                result.IntentType = "product_lookup";
                result.RouteFlow = ChatFlowType.ProductLookup;
                result.IsFollowUp = false;
                result.FollowUpType = null;
                result.HasDeterministicProductIntent = true;
                result.IsOpenRecommendation = false;
                result.IsProductSearch = false;
                result.IsOutOfScope = false;
                result.IsNoise = false;
                return;
            }

            if (hasRecommendationCue)
                return;

            bool asksCc = Regex.IsMatch(text, @"\bcc\b", RegexOptions.IgnoreCase)
               || ContainsAny(text, "bao nhieu cc", "bao nhieu phan khoi", "dung tich", "phan khoi");
            bool asksStock = ContainsAny(text,
      "con hang",
      "ton kho",
      "con khong",
      "con ko",
      "con k",
      "co khong",
      "co ko",
      "co k",
      "het hang",
      "co san",
      "con may chiec",
      "may chiec",
      "bao nhieu chiec",
      "con bao nhieu",
      "so luong",
      "ton bao nhieu")
      || Regex.IsMatch(text, @"\bcon\s+.+\s+(khong|ko|k)\b", RegexOptions.IgnoreCase)
      || Regex.IsMatch(text, @"\b.+\s+con\s+(khong|ko|k)\b", RegexOptions.IgnoreCase)
      || Regex.IsMatch(text, @"\b.+\s+co\s+(khong|ko|k)\b", RegexOptions.IgnoreCase)
      || Regex.IsMatch(text, @"\b.+\s+con\s+hang\s+(khong|ko|k)\b", RegexOptions.IgnoreCase);

            bool asksPrice = ContainsAny(text, "gia", "may tien")
                             || (text.Contains("bao nhieu") && !asksCc);

            bool asksDetail = ContainsAny(text,
                "cho xem",
"xem",
"mo ta xe",
"thong tin xe",
"gioi thieu",
"gioi thieu xe",
                "chi tiet",
                "thong tin",
                "mo ta",
                "co gi",
                "co gi noi bat",
                "noi bat",
                "tu van ve",
                "tu van them",
                "noi them",
                "review",
                "danh gia",
                "xe nay the nao",
                "mau nay the nao",
                "xem chi tiet");

            if (asksCc)
                result.LookupField = "cc";
            else if (asksStock)
                result.LookupField = "stock";
            else if (asksPrice)
                result.LookupField = "price";
            else if (asksDetail)
                result.LookupField = "detail";
            bool isShortLookupFollowUp =
    !hasMentionedProduct &&
    !string.IsNullOrWhiteSpace(result.LookupField) &&
    text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length <= 6;

            if (isShortLookupFollowUp)
            {
                result.IsDirectProductLookup = true;
                result.LookupTargetType = "product";
                result.IntentType = "product_lookup";
                result.RouteFlow = ChatFlowType.ProductLookup;
                result.IsFollowUp = true;
                result.FollowUpType = "lookup_followup";
                result.HasDeterministicProductIntent = true;
                result.IsOutOfScope = false;
                result.IsNoise = false;
                return;
            }
            bool looksLikeSpecificUnknownProductLookup =
       !hasMentionedProduct &&
       !string.IsNullOrWhiteSpace(result.LookupField) &&
       Regex.IsMatch(
           text,
           @"^(?:xe\s+)?[a-z0-9\s]{2,80}\s+(?:co|con|con hang)\s+(?:khong|ko|k)$",
           RegexOptions.IgnoreCase);

            if (looksLikeSpecificUnknownProductLookup)
            {
                result.IsDirectProductLookup = true;
                result.LookupTargetType = "product";
                result.HasDeterministicProductIntent = true;
                return;
            }
            if (hasMentionedProduct && !string.IsNullOrWhiteSpace(result.LookupField))
            {
                result.IsDirectProductLookup = true;
                result.LookupTargetType = "product";
                result.HasDeterministicProductIntent = true;
                return;
            }

            if (hasMentionedProduct && result.MentionedProducts.Count == 1)
            {
                bool hasExplicitLookupCue = ContainsAny(text,
    "cho xem",
    "xem",
    "thong tin",
    "chi tiet",
    "mo ta",
    "review",
    "co gi noi bat",
    "noi bat",
    "gia",
    "bao nhieu",
    "con hang",
    "ton kho",
    "mau gi",
    "mau nao",
    "loai xe",
    "dong xe",
    "cua hang nao",
    "hang nao");

                bool hasRecommendationLikeCue = ContainsAny(text,
                    "tu van",
                    "goi y",
                    "phu hop",
                    "nen mua",
                    "xe nao",
                    "chon xe",
                    "mua xe",
                    "giong",
                    "tuong tu",
                    "vision-like");

                bool isLookupIntent =
                    IsBareProductMention(text, result.MentionedProducts[0]) ||
                    hasExplicitLookupCue ||
                    !hasRecommendationLikeCue;

                if (isLookupIntent)
                {
                    result.IsDirectProductLookup = true;
                    result.LookupTargetType = "product";
                    result.LookupField = "detail";
                    result.IntentType = "product_lookup"; // Nhánh Voice cần dòng này
                    result.HasDeterministicProductIntent = true;
                    // Nếu là lookup rõ ràng, có thể return hoặc để luồng chạy tiếp tùy logic cũ
                }
            }
        }
        private static bool LooksLikeCategoryCatalogQuestion(string text, ParsedIntent result)
        {
            bool hasCategory =
                ContainsAny(text,
                    "xe ga",
                    "tay ga",
                    "xe so",
                    "xe số",
                    "con tay",
                    "côn tay",
                    "xe con",
                    "xe côn");

            bool asksCatalog =
                ContainsAny(text,
                    "co khong",
                    "có không",
                    "co ko",
                    "co k",
                    "co xe nao",
                    "có xe nào",
                    "cho xem",
                    "liet ke",
                    "liệt kê",
                    "shop co",
                    "cua hang co");

            return hasCategory &&
                   asksCatalog &&
                   (result.MentionedProducts == null || result.MentionedProducts.Count == 0);
        }
        private static void ParseIntentType(string text, ParsedIntent result)
        {
           
            if (result.IsGreeting)
            {
                result.IntentType = "greeting";
                return;
            }

            if (result.IsOutOfScope)
            {
                result.IntentType = "out_of_scope";
                return;
            }

            if (result.IsOrderLookup)
            {
                result.IntentType = "order_lookup";
                return;
            }

            if (LooksLikeOrdinalCompareIntent(text, result))
            {
                result.IntentType = "compare";
                result.IsDirectCompare = true;
                result.IsFollowUp = true;
                result.FollowUpType = "compare";
                result.RouteFlow = ChatFlowType.Compare;
                result.HasDeterministicProductIntent = true;
                return;
            }


            if (string.Equals(result.IntentType, ChatFlowType.ServiceInfo, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(result.IntentType, ChatFlowType.PolicyInfo, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (LooksLikeSemanticRecommendationPhrase(text, result))
            {
                result.IntentType = "recommend";
                result.RouteFlow = ChatFlowType.Recommendation;
                result.IsOpenRecommendation = true;
                result.IsFollowUp = false;
                result.IsProductSearch = false;
                result.IsDirectProductLookup = false;
                result.LookupField = null;
                result.LookupTargetType = null;
                result.HasFreshConsultationSignal = true;
                return;
            }

            if (text.StartsWith("xe ") &&
                (result.WantsFuelSaving ||
                 result.WantsLargeStorage ||
                 result.WantsEasyControl ||
                 result.NeedsLowSeat ||
                 result.RequestedStyles.Any() ||
                 text.Contains("tiet kiem xang") ||
                 text.Contains("cop rong") ||
                 text.Contains("de di") ||
                 text.Contains("de chong chan")))
            {
                result.IntentType = "recommend";
                result.RouteFlow = ChatFlowType.Recommendation;
                result.IsOpenRecommendation = true;
                result.IsFollowUp = false;
                result.HasFreshConsultationSignal = true;
                return;
            }

            if (IsExplicitCompareIntent(text, result.MentionedProducts.Count, result.ComparisonFeature) ||
    LooksLikeImplicitCompareBetweenProducts(text, result))
            {
                result.IntentType = "compare";
                result.RouteFlow = ChatFlowType.Compare;
                result.IsDirectCompare = true;
                result.IsFollowUp = false;
                result.FollowUpType = null;
                result.HasDeterministicProductIntent = true;

                result.IsProductSearch = false;
                result.IsOpenRecommendation = false;
                result.IsDirectProductLookup = false;

                result.ExcludedBrands.Clear();
                result.ExcludedProducts.Clear();
                result.ExcludedCategories.Clear();

                return;
            }

            if (LooksLikeCompareWithBrandOnly(text, result))
            {
                result.IntentType = "compare";
                result.IsDirectCompare = false;
                result.IsFollowUp = false;
                result.FollowUpType = "compare_missing_product";
                result.HasDeterministicProductIntent = true;
                return;
            }
            if (LooksLikeExplicitProductListRequest(text))
            {
                result.IntentType = "product_search";
                result.IsProductSearch = true;
                result.IsOpenRecommendation = false;
                result.IsFollowUp = false;
                result.FollowUpType = null;
                result.Action = ConversationAction.None;
                result.KeepConstraints = false;
                result.ExcludePreviousProducts = false;
                result.ExcludePreviousBrands = false;
                result.HasFreshConsultationSignal = false;
                result.HasExpandRecommendationSignal = false;
                result.HasNarrowRefinementSignal = false;
                result.HasDeterministicProductIntent = true;

                result.IsOpenRecommendation = false;
                result.IsDirectProductLookup = false;
                result.IsFollowUp = false;
                result.FollowUpType = null;
                result.HasFreshConsultationSignal = false;
                result.HasExpandRecommendationSignal = false;
                result.HasNarrowRefinementSignal = false;
                result.ExcludedProducts.Clear();

                return;
            }
            if (LooksLikePickBestRequest(text))
            {
                result.IntentType = "followup";
                result.IsFollowUp = true;
                result.FollowUpType = "pick_best";
                result.RouteFlow = ChatFlowType.RecommendationFollowUp;
                result.HasDeterministicProductIntent = true;

                result.IsOutOfScope = false;
                result.IsNoise = false;
                result.IsOpenRecommendation = false;
                result.IsDirectProductLookup = false;
                result.LookupField = null;

                return;
            }
            if (IsFollowUpCompareQuestion(text))
            {
                result.IntentType = "followup";
                result.IsFollowUp = true;
                result.FollowUpType = "compare_feature";
                result.RouteFlow = ChatFlowType.Compare;

                if (ContainsAny(text, "re hon", "gia"))
                    result.ComparisonFeature = "price";

                return;
            }
            if (result.ExcludedProducts.Any() ||
      result.ExcludedBrands.Any() ||
      result.ExcludedCategories.Any())
            {
                if (result.HasFreshConsultationSignal ||
                    !string.IsNullOrWhiteSpace(result.Category) ||
                    !string.IsNullOrWhiteSpace(result.Brand) ||
                    !string.IsNullOrWhiteSpace(result.Target) ||
                    result.ForSchool ||
                    result.ForWork ||
                    result.ForCity ||
                    result.ForTour ||
                    result.PriceMin.HasValue ||
                    result.PriceMax.HasValue ||
                    result.TargetPrice.HasValue)
                {
                    result.IntentType = "recommend";
                    result.IsOpenRecommendation = true;
                    result.IsFollowUp = false;
                    result.FollowUpType = null;
                    result.HasDeterministicProductIntent = false;
                    return;
                }

                result.IntentType = "refine";
                result.IsFollowUp = true;
                result.FollowUpType = "exclude";
                result.IsDirectCompare = false;
                result.HasDeterministicProductIntent = true;
                return;
            }
            if (LooksLikeBrandCatalogSearchRequest(text, result))
            {
                result.IntentType = "product_search";
                result.RouteFlow = ChatFlowType.ProductSearch;
                result.IsProductSearch = true;
                result.IsOpenRecommendation = false;
                result.IsFollowUp = false;
                result.FollowUpType = null;
                result.IsBrandSwitch = false;
                result.LookupField = null;
                result.LookupTargetType = "brand_catalog";
                result.KeepConstraints = false;
                result.ExcludePreviousProducts = false;
                result.HasDeterministicProductIntent = true;

                result.MentionedProducts.Clear();
                result.ExcludedProducts.Clear();
                result.ExcludedCategories.Clear();

                return;
            }
            if (IsSwitchBrandIntent(text, result.Brand))
            {
                result.IntentType = "brand_switch";
                result.IsBrandSwitch = true;
                result.IsFollowUp = true;
                result.FollowUpType = "switch_brand";
                result.IsDirectCompare = false;
                result.ComparisonFeature = null;
                result.HasDeterministicProductIntent = true;
                return;
            }
            if (result.ExcludedProducts.Any())
            {
                result.IntentType = "refine";
                result.IsFollowUp = true;
                result.FollowUpType = "exclude_product";
                result.HasDeterministicProductIntent = true;
                return;
            }
            if (LooksLikeChangeProductIntent(text))
            {
                result.IntentType = "refine";
                result.IsFollowUp = true;
                result.FollowUpType = "change_product";

                result.Action = ConversationAction.ChangeProduct;
                result.KeepConstraints = true;
                result.ExcludePreviousProducts = true;

                result.HasNarrowRefinementSignal = true;
                result.HasDeterministicProductIntent = true;
                return;
            }
            if (result.IsDirectProductLookup)
            {
                result.IntentType = "product_lookup";
                return;
            }

            if (result.IsProductCountQuery)
            {
                result.IntentType = "product_search";
                result.IsProductSearch = true;
                result.HasDeterministicProductIntent = true;
                return;
            }

            if (result.HasFreshConsultationSignal)
            {
                result.IntentType = "recommend";
                result.IsOpenRecommendation = true;
                result.IsFollowUp = false;
                result.HasDeterministicProductIntent = false;
                return;
            }


            if (result.HasExpandRecommendationSignal)
            {
                result.IntentType = "refine";
                result.IsFollowUp = true;
                result.FollowUpType = "expand_recommendation";
                result.HasDeterministicProductIntent = true;
                return;
            }
            if (result.HasNarrowRefinementSignal && LooksLikeContextDependentFollowUp(text, result))
            {
                result.IntentType = "followup";
                result.IsFollowUp = true;
                result.FollowUpType = "narrow_refinement";
                result.HasDeterministicProductIntent = true;
                return;
            }

            if (IsRefineIntent(text))
            {
                result.IntentType = "refine";
                result.IsFollowUp = true;
                result.FollowUpType = "refine";
                result.HasDeterministicProductIntent = true;
                return;
            }
         
            if (IsRecommendationFollowUpIntent(text, result))
            {
                result.IntentType = "followup";
                result.IsFollowUp = true;
                result.FollowUpType = "rerank_previous_list";
                result.HasDeterministicProductIntent = true;
                return;
            }


            if (result.HasFreshConsultationSignal)
            {
                result.IntentType = "recommend";
                result.IsOpenRecommendation = true;
                result.HasDeterministicProductIntent = false;
            }

            if (result.IsDirectProductLookup)
            {
                result.IntentType = "product_lookup";

                return;
            }

            if (LooksLikeProductSearch(text, result))
            {
                result.IntentType = "product_search";
                result.IsProductSearch = true;
                result.HasDeterministicProductIntent = true;
                return;
            }

            if (LooksLikeOpenRecommendation(text, result))
            {
                result.IntentType = "recommend";
                result.IsOpenRecommendation = true;
                return;
            }

            result.IntentType = "unknown";
        }
        

        private static void ParsePolicyServiceSignals(string text, ParsedIntent result)
        {
            if (string.IsNullOrWhiteSpace(text))
                return;
            if (result.MentionedProducts != null &&
    result.MentionedProducts.Any() &&
    ContainsAny(text,
        "thong tin",
        "thông tin",
        "chi tiet",
        "chi tiết",
        "cho xem",
        "xem",
        "mo ta",
        "mô tả",
        "review",
        "danh gia",
        "đánh giá",
        "tu van",
        "tư vấn",
        "gioi thieu",
        "giới thiệu"))
            {
                result.IntentType = "product_lookup";
                result.RouteFlow = ChatFlowType.ProductLookup;
                result.IsDirectProductLookup = true;
                result.LookupTargetType = "product";
                result.LookupField = "detail";
                result.IsProductSearch = false;
                result.IsOpenRecommendation = false;
                result.IsFollowUp = false;
                result.FollowUpType = null;
                result.HasDeterministicProductIntent = true;
                return;
            }
            var slot = InferPolicySlot(text);
            var hasKnowledgeQuestion =
     !string.IsNullOrWhiteSpace(slot) ||
     ContainsAny(text,
         "tra gop", "lai suat", "tra truoc", "vay", "ngan hang", "tin dung",
         "bao hanh", "bao duong", "sua chua", "cuu ho",
         "giay to", "giay tu", "ho so", "mua xe can gi", "mua xe can giay to", "mua xe can giay tu",
         "khi mua xe can gi", "khi mua xe can giay to", "khi mua xe can giay tu",
         "bien so", "ca vet", "dang ky", "truoc ba",
         "giao hang", "van chuyen", "noi thanh", "ngoai thanh", "khu vuc", "mien phi",
         "bao hiem", "khuyen mai", "phong thuy", "menh", "mau xe", "hop mau",
         "dat coc", "hoan coc", "doi tra", "thu cu", "doi moi",
         "thanh toan", "quet the", "mua xe online", "lai thu", "test ride",
         "gia lan banh", "bao giay", "gia niem yet", "thu cu doi moi",
         "my honda", "y-connect", "ung dung", "hao xang", "co san", "giao ngay");

            if (!hasKnowledgeQuestion)
                return;

            result.IntentType = IsOperationalService(text)
                ? ChatFlowType.ServiceInfo
                : ChatFlowType.PolicyInfo;
            result.RouteFlow = result.IntentType;
            result.PolicySlot = slot;
            result.IsProductSearch = false;
            result.IsOpenRecommendation = false;
            result.IsDirectProductLookup = false;
            result.IsFollowUp = false;
            result.LookupField = null;
            result.LookupTargetType = null;
            result.HasFreshConsultationSignal = false;
            result.HasExpandRecommendationSignal = false;
            result.HasNarrowRefinementSignal = false;
            result.RecommendationContextActionHint = null;
            result.HasDeterministicProductIntent = false;
        }

        private static string? InferPolicySlot(string text)
        {
            if (ContainsAny(text,
    "mua xe can gi",
    "mua xe can giay to",
    "mua xe can giay tu",
    "khi mua xe can gi",
    "khi mua xe can giay to",
    "khi mua xe can giay tu",
    "giay tu",
    "giay to mua xe",
    "giay to khi mua xe"))
            {
                return "purchase_documents";
            }
            if (ContainsAny(text, "ho so", "giay to can chuan bi", "can chuan bi", "cmnd", "cccd", "ho khau", "kt3", "sao ke", "hop dong lao dong"))
                return "documents";

            if (ContainsAny(text, "dieu kien", "thu nhap", "do tuoi", "no xau", "cic", "bao lanh"))
                return "conditions";

            if (ContainsAny(text, "quy trinh", "thu tuc", "cac buoc", "lam sao", "dang ky the nao"))
                return "process";

            if (ContainsAny(text, "lai suat", "0%", "uu dai"))
                return "interest";

            if (ContainsAny(text, "ky han", "kỳ hạn", "ki han", "kì hạn", "bao lau", "thoi gian vay", "may thang", "mấy tháng"))
                return "loan_term";

            if (ContainsAny(text, "tra truoc", "down payment"))
                return "down_payment";

            if (ContainsAny(text, "hang thang", "moi thang", "tra moi thang"))
                return "monthly_payment";

            if (ContainsAny(text, "tat toan", "tra som", "phi phat"))
                return "early_settlement";

            if (ContainsAny(text, "bao hanh", "bao hanh bao lau", "may nam", "km"))
                return "warranty_period";

            if (ContainsAny(text, "dong co"))
                return "warranty_engine";

            if (ContainsAny(text, "khung xe", "moi han", "nứt gãy", "nut gay"))
                return "warranty_frame";

            if (ContainsAny(text, "phu tung", "linh kien"))
                return "warranty_parts";

            if (ContainsAny(text, "dieu kien bao hanh", "trung tam uy quyen", "phieu bao hanh", "tu y sua chua"))
                return "warranty_conditions";

            if (ContainsAny(text, "khong bao hanh", "hao mon", "lop xe", "ma phanh", "bugi", "bong den", "dau nhot"))
                return "warranty_exclusion";

            if (ContainsAny(text, "goi bao duong", "bao duong co ban", "bao duong nang cao", "bao duong cao cap"))
                return "service_package";

            if (ContainsAny(text, "goi co ban", "500.000"))
                return "basic_service_package";

            if (ContainsAny(text, "goi nang cao", "800.000", "xe de lau", "ac quy"))
                return "advanced_service_package";

            if (ContainsAny(text, "goi cao cap", "1.200.000", "he thong treo"))
                return "premium_service_package";

            if (ContainsAny(text, "lich bao duong", "dinh ky", "bao duong khi nao", "500km", "3000km", "6000km"))
                return "maintenance_schedule";

            if (ContainsAny(text, "ro-dai", "ro dai", "500km dau", "thay nhot lan dau"))
                return "break_in_service";

            if (ContainsAny(text, "noi thanh", "nội thành", "ngoai thanh", "ngoại thành", "khu vuc", "khu vực"))
                return "delivery_area";

            if (ContainsAny(text, "phi giao", "tien giao", "giao hang bao nhieu", "giao co mien phi"))
                return "delivery_fee";

            if (ContainsAny(text, "giao bao lau", "giao may ngay", "giao may gio", "thoi gian giao"))
                return "delivery_time";

            if (ContainsAny(text, "rui ro van chuyen", "trach nhiem van chuyen", "hu hong khi giao"))
                return "delivery_risk";

            if (ContainsAny(text, "dieu kien giao", "thanh toan du", "co mat nhan xe"))
                return "delivery_conditions";

            if (ContainsAny(text, "kiem tra khi nhan", "no may", "kiem tra ngoai quan"))
                return "delivery_inspection";

            if (ContainsAny(text, "phi", "mien phi", "miễn phí", "bao nhieu tien", "gia dich vu", "phi giao", "phi bien so"))
                return "fee";

            if (ContainsAny(text, "phong thuy", "phong thủy", "menh", "mệnh", "mau xe", "màu xe", "hop mau", "hợp màu", "kim", "moc", "thuy", "hoa", "tho"))
                return "fengshui_color";

            if (ContainsAny(text, "giay to bat buoc", "giay to xe", "ca vet", "dang ky xe", "tnds bat buoc"))
                return "required_vehicle_documents";

            if (ContainsAny(text, "bam bien", "ca vet", "bao lau co bien", "bao lau co ca vet"))
                return "registration_time";

            if (ContainsAny(text, "bao bien", "lam giay to tron goi", "ct07", "vneid", "tam tru"))
                return "plate_service";

            if (ContainsAny(text, "tu dang ky", "to khai", "nop le phi", "thu tuc dang ky xe"))
                return "registration_process";

            if (ContainsAny(text, "gia niem yet", "gia xe tren web"))
                return "listed_price";

            if (ContainsAny(text, "gia lan banh", "bao giay", "gia ra bien"))
                return "onroad_price";

            if (ContainsAny(text, "phi cap bien", "phi bien so", "bien so bao nhieu"))
                return "plate_fee";

            if (ContainsAny(text, "le phi truoc ba", "truoc ba"))
                return "registration_tax";

            if (ContainsAny(text, "bien so dinh danh", "giu lai bien", "bien di theo nguoi"))
                return "plate_identity";

            if (ContainsAny(text, "dat coc", "giu xe"))
                return "deposit";

            if (ContainsAny(text, "muc coc", "tien coc", "coc bao nhieu"))
                return "deposit_amount";

            if (ContainsAny(text, "hoan", "hoan coc", "doi tra", "tra xe"))
                return "refund";

            if (ContainsAny(text, "chua xuat hoa don", "da xuat hoa don", "lan banh", "xe cu"))
                return "return_boundary";

            if (ContainsAny(text, "dieu kien doi tra", "nguyen tem", "niem phong", "phu kien", "qua tang"))
                return "return_conditions";

            if (ContainsAny(text, "quy trinh doi tra", "mang xe", "ktv kiem tra", "hoan tien"))
                return "return_process";

            if (ContainsAny(text, "khau hao", "mat gia", "10-20%"))
                return "depreciation";

            if (ContainsAny(text, "bao hiem bat buoc", "tnds"))
                return "compulsory_insurance";

            if (ContainsAny(text, "bao hiem tu nguyen", "bao hiem toan dien", "bao hiem vat chat"))
                return "voluntary_insurance";

            if (ContainsAny(text, "bao hiem mat cap", "mat cap", "chia goc", "ho so cong an"))
                return "theft_insurance";

            if (ContainsAny(text, "bao hiem tai nan"))
                return "accident_insurance";

            if (ContainsAny(text, "khuyen mai hien tai", "uu dai hien tai", "chuong trinh khuyen mai"))
                return "current_promotion";

            if (ContainsAny(text, "khuyen mai sinh vien", "the sinh vien", "giay bao trung tuyen"))
                return "student_promotion";

            if (ContainsAny(text, "dieu kien khuyen mai", "qua hien vat", "quy doi tien mat"))
                return "promotion_conditions";

            if (ContainsAny(text, "thu cu doi moi", "dinh gia xe cu", "len doi"))
                return "tradein_valuation";

            if (ContainsAny(text, "giay to xe cu", "xe chinh chu", "so khung", "so may", "uy quyen"))
                return "tradein_documents";

            if (ContainsAny(text, "tro gia", "voucher"))
                return "tradein_voucher";

            if (ContainsAny(text, "thanh toan chenh lech", "phan chenh lech"))
                return "tradein_payment";

            if (ContainsAny(text, "hinh thuc thanh toan", "tien mat", "chuyen khoan", "atm"))
                return "payment_methods";

            if (ContainsAny(text, "phi quet the", "the tin dung", "visa", "mastercard", "jcb"))
                return "credit_card_fee";

            if (ContainsAny(text, "mua xe online", "video call", "so khung so may"))
                return "online_purchase";

            if (ContainsAny(text, "xe nao duoc lai thu", "dong xe lai thu", "co san lai thu"))
                return "testride_models";

            if (ContainsAny(text, "dieu kien lai thu", "bang lai", "a1", "a2"))
                return "testride_conditions";

            if (ContainsAny(text, "quy trinh lai thu", "dat lich lai thu", "sa hinh"))
                return "testride_process";

            if (ContainsAny(text, "my honda", "y-connect", "ung dung", "bluetooth", "so bao hanh dien tu"))
                return "smart_app";

            if (ContainsAny(text, "cuu ho truong hop nao", "thung lop", "chet may", "mat chia khoa", "het xang"))
                return "rescue_cases";

            if (ContainsAny(text, "phi cuu ho", "cuu ho mien phi", "10km"))
                return "rescue_fee";

            if (ContainsAny(text, "hao xang", "ton xang", "lit/100km"))
                return "fuel_consumption_faq";

            if (ContainsAny(text, "bao hanh toan quoc", "ve que bao hanh", "head", "yamaha town"))
                return "nationwide_warranty";

            if (ContainsAny(text, "sao moi noi mot gia", "phi bien so moi noi", "phan vung"))
                return "plate_fee_reason";

            if (ContainsAny(text, "co san khong", "giao ngay", "check kho", "mau dac biet"))
                return "stock_availability";

            return null;
        }

        private static bool IsOperationalService(string text)
        {
            return ContainsAny(text,
                "bao duong", "sua chua", "cuu ho", "giao hang", "van chuyen",
                "noi thanh", "ngoai thanh", "lai thu", "test ride", "bao hiem", "thanh toan");
        }

        private static bool LooksLikeProductRecommendationOrSearch(string text, ParsedIntent result)
        {
            if (string.IsNullOrWhiteSpace(text))
                return false;

            bool hasRecommendationCue = ContainsAny(text,
                "tu van xe",
                "goi y xe",
                "nen mua xe",
                "tim xe",
                "chon xe",
                "mua xe",
                "mau xe nao",
                "xe nao",
                "phu hop");

            bool hasVehicleCue = ContainsAny(text,
                "xe",
                "xe may",
                "xe ga",
                "tay ga",
                "xe so",
                "con tay",
                "mau xe");

            bool hasBudgetCue =
                result.PriceMin.HasValue ||
                result.PriceMax.HasValue ||
                result.TargetPrice.HasValue ||
                Regex.IsMatch(text, @"\b\d+([.,]\d+)?\s*(trieu|tr|cu|chai)\b", RegexOptions.IgnoreCase) ||
                ContainsAny(text,
                    "khoang",
                    "tam",
                    "duoi",
                    "tren",
                    "toi da",
                    "khong qua",
                    "it nhat");

            bool hasProductFilter =
                !string.IsNullOrWhiteSpace(result.Brand) ||
                !string.IsNullOrWhiteSpace(result.Category) ||
                !string.IsNullOrWhiteSpace(result.Target) ||
                result.ForSchool ||
                result.ForWork ||
                result.ForCity ||
                result.ForTour ||
                result.WantsFuelSaving ||
                result.WantsLargeStorage ||
                result.WantsEasyControl ||
                result.NeedsLowSeat ||
                result.RequestedStyles.Any();

            bool alreadyProductIntent =
                result.IsProductSearch ||
                result.IsOpenRecommendation ||
                result.HasFreshConsultationSignal ||
                result.HasExpandRecommendationSignal ||
                string.Equals(result.IntentType, "product_search", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(result.IntentType, "recommend", StringComparison.OrdinalIgnoreCase);

            return alreadyProductIntent ||
                   hasRecommendationCue ||
                   (hasVehicleCue && hasBudgetCue) ||
                   (hasVehicleCue && hasProductFilter);
        }

        private static void ParseFollowUp(string text, ParsedIntent result)
        {
            if (result.IntentType == "compare")
            {
                result.IsFollowUp = result.MentionedProducts.Count < 2;
                if (result.IsFollowUp)
                    result.FollowUpType ??= "compare";
                return;
            }

            if (result.IntentType == "refine" ||
                result.IntentType == "followup" ||
                result.IntentType == "brand_switch")
            {
                result.IsFollowUp = true;
            }

            if (result.HasFreshConsultationSignal)
            {
                result.IsFollowUp = false;
            }
        }
        private static bool LooksLikePickBestRequest(string text)
        {
            return ContainsAny(text,
                "chon giup 1 xe",
                "chon giup mot xe",
                "chon cho toi 1 xe",
                "chon cho minh 1 xe",
                "chon cho t 1 xe",
                "chon cho toi mot xe",
                "chon cho minh mot xe",
                "chon cho t mot xe",
                "chon 1 xe tot nhat",
                "chon mot xe tot nhat",
                "chon ra 1 mau",
                "chon ra mot mau",
                "chon ra 1 xe",
                "chon ra mot xe",
                "chon 1 mau phu hop nhat",
                "chon mot mau phu hop nhat",
                "chon 1 mau",
                "chon mot mau",
                "chon 1 xe",
                "chon mot xe",
                "chon xe nao",
                "chon mau nao",
                "xe nao tot nhat",
                "xe nao dang mua nhat",
                "mau nao tot nhat",
                "mau nao dang mua nhat",
                "mau nao phu hop nhat",
                "xe nao phu hop nhat",
                "chot giup 1 xe",
                "chot giup mot xe",
                "chot mau nao",
                "chot xe nao",
                "chot mau",
                "chot xe",
                "lay con nao",
                "lay xe nao",
                "lay mau nao",
                "nen chon xe nao",
                "nen mua xe nao",
                "chon cho t 1 xe",
"chon cho t mot xe",
"chon cho toi mot xe",
"chon cho minh mot xe",
"chon 1 mau",
"chon mot mau",
"chon xe nao",
"chon mau nao",
"chot mau nao",
"chot xe nao",
"chot mau",
"chot xe",
"lay con nao",
"lay xe nao",
"lay mau nao",
"mau nao nen lay",
"xe nao nen lay",
"chot con nao",
"chot em nao");
        }
        private static void ParseRouteFlow(string text, ParsedIntent result)
        {
            if (result.IsGreeting)
            {
                result.RouteFlow = ChatFlowType.Greeting;
                return;
            }

            if (result.IsOutOfScope)
            {
                result.RouteFlow = ChatFlowType.OutOfScope;
                return;
            }

            if (result.IsOrderLookup)
            {
                result.RouteFlow = ChatFlowType.OrderLookup;
                return;
            }

            if (string.Equals(result.FollowUpType, "compare_missing_product", StringComparison.OrdinalIgnoreCase))
            {
                result.RouteFlow = ChatFlowType.Unknown;
                return;
            }
            if (result.IsDirectCompare && LooksLikeOrdinalCompareIntent(text, result))
            {
                result.RouteFlow = ChatFlowType.Compare;
                return;
            }
            if (result.IsDirectCompare && result.MentionedProducts.Count >= 2)
            {
                 result.RouteFlow = ChatFlowType.Compare;
                return;
            }

            if (string.Equals(result.IntentType, ChatFlowType.ServiceInfo, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(result.IntentType, ChatFlowType.PolicyInfo, StringComparison.OrdinalIgnoreCase))
            {
                result.RouteFlow = result.IntentType;
                return;
            }

            if (result.IsDirectCompare)

            {
                result.RouteFlow = ChatFlowType.Compare;
                return;
            }

            if (result.IsDirectProductLookup)
            {
                result.RouteFlow = ChatFlowType.ProductLookup;
                return;
            }
            if (string.Equals(result.FollowUpType, "restart_recommendation", StringComparison.OrdinalIgnoreCase))
            {
                result.RouteFlow = ChatFlowType.Recommendation;
                return;
            }
            if (string.Equals(result.FollowUpType, "compare_feature", StringComparison.OrdinalIgnoreCase))
            {
                result.RouteFlow = ChatFlowType.Compare;
                return;
            }
            if (result.IntentType == "followup")
            {
                result.RouteFlow = ChatFlowType.RecommendationFollowUp;
                return;
            }

            if (result.IntentType == "refine")
            {
                result.RouteFlow = ChatFlowType.Refinement;
                return;
            }

            if (result.IntentType == "brand_switch")
            {
                result.RouteFlow = ChatFlowType.BrandSwitch;
                return;
            }

            if (result.IsProductSearch)
            {
                result.RouteFlow = ChatFlowType.ProductSearch;
                return;
            }

            if (result.HasFreshConsultationSignal || result.IsOpenRecommendation)
            {
                result.RouteFlow = ChatFlowType.Recommendation;
                return;
            }

            result.RouteFlow = ChatFlowType.Unknown;
        }

        private static void ParseProductCountSignals(string text, ParsedIntent result)
        {
            if (string.IsNullOrWhiteSpace(text))
                return;

            bool mentionsShopInventory =
                ContainsAny(text, "shop", "cua hang", "ben minh", "ben shop", "hien co", "dang co") ||
                !string.IsNullOrWhiteSpace(result.Brand) ||
                !string.IsNullOrWhiteSpace(result.Category);

            bool asksBrandListOrCount =
    ContainsAny(text,
        "bao nhieu hang",
        "may hang",
        "co cac hang nao",
        "co nhung hang nao",
        "shop co hang gi",
        "shop co hang nao",
        "shop ban hang nao",
        "ben minh co hang gi",
        "ben minh co hang nao",
        "ben minh ban hang nao",
        "cua hang co hang nao",
        "cua hang co hang gi",
        "cac hang xe",
        "nhung hang xe",
        "danh sach hang",
        "liet ke hang",
        "hang xe nao");

            bool asksProductCount =
                ContainsAny(text,
                    "bao nhieu xe",
                    "may xe",
                    "bao nhieu mau",
                    "may mau",
                    "so luong xe",
                    "tong so xe",
                    "co bao nhieu",
                    "dang co bao nhieu",
                    "hien co bao nhieu");

            if (!mentionsShopInventory && !asksBrandListOrCount)
                return;

            if (!asksBrandListOrCount && !asksProductCount)
                return;

            if (result.MentionedProducts.Count > 0)
                return;

            result.IsProductCountQuery = true;
            result.IsProductSearch = true;
            result.LookupField = null;
            result.LookupTargetType = "catalog_count";
            result.HasDeterministicProductIntent = true;
        }
        private static void ParseProductRankingSignals(string text, ParsedIntent result)
        {
            if (string.IsNullOrWhiteSpace(text))
                return;

            bool asksCheapest =
                ContainsAny(text,
                    "xe re nhat",
                    "mau re nhat",
                    "re nhat",
                    "xe gia thap nhat",
                    "mau gia thap nhat",
                    "xe thap nhat",
                    "gia re nhat");

            bool asksMostExpensive =
                ContainsAny(text,
                    "xe dat nhat",
                    "mau dat nhat",
                    "dat nhat",
                    "xe gia cao nhat",
                    "mau gia cao nhat",
                    "xe cao nhat",
                    "gia cao nhat");

            if (!asksCheapest && !asksMostExpensive)
                return;

            result.IsProductRankingQuery = true;
            result.ProductRankingType = asksCheapest ? "min_price" : "max_price";

            result.IntentType = "product_search";
            result.RouteFlow = ChatFlowType.ProductSearch;
            result.IsProductSearch = true;

            result.IsDirectProductLookup = false;
            result.IsOpenRecommendation = false;
            result.IsFollowUp = false;
            result.FollowUpType = null;
            result.LookupField = null;
            result.LookupTargetType = null;

            result.HasDeterministicProductIntent = true;
            result.IsOutOfScope = false;
            result.IsNoise = false;
        }
        private static void ResolveBrandAndCategoryConflicts(ParsedIntent result)
        {
            if (!string.IsNullOrWhiteSpace(result.Brand) &&
                result.ExcludedBrands.Contains(result.Brand))
            {
                result.Brand = null;
            }

            if (!string.IsNullOrWhiteSpace(result.Category) &&
                result.ExcludedCategories.Contains(result.Category))
            {
                result.Category = null;
            }
        }

        private static void ParseCategory(string text, ParsedIntent result)
        {
            if (HasPositiveCategorySignal(text, "xe ga"))
            {
                result.Category = "xe ga";
                result.ExcludedCategories.Remove("xe ga");
                return;
            }

            if (HasPositiveCategorySignal(text, "xe số"))
            {
                result.Category = "xe số";
                result.ExcludedCategories.Remove("xe số");
                return;
            }

            if (HasPositiveCategorySignal(text, "côn tay"))
            {
                result.Category = "côn tay";
                result.ExcludedCategories.Remove("côn tay");
                return;
            }

            if (!result.ExcludedCategories.Contains("xe ga") &&
                ContainsAny(text, "xe ga", "tay ga", "scooter"))
            {
                result.Category = "xe ga";
                return;
            }

            if (!result.ExcludedCategories.Contains("xe số") &&
                ContainsAny(text, "xe so", "xe số"))
            {
                result.Category = "xe số";
                return;
            }

            if (!result.ExcludedCategories.Contains("côn tay") &&
                ContainsAny(text, "con tay", "côn tay", "xe con", "xe côn"))
            {
                result.Category = "côn tay";
            }
        }
        private static bool IsBareProductMention(string text, string productName)
        {
            if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(productName))
                return false;

            var normalizedProduct = Normalize(productName);

            var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        normalizedProduct
    };

            foreach (var alias in ProductAliasMap)
            {
                if (string.Equals(alias.Value, productName, StringComparison.OrdinalIgnoreCase))
                    allowed.Add(alias.Key);
            }

            return allowed.Any(x => string.Equals(text.Trim(), x, StringComparison.OrdinalIgnoreCase));
        }
        private static void ParseExcludedCategory(string text, ParsedIntent result)
        {
            bool likesXeGa = HasPositiveCategorySignal(text, "xe ga");
            bool likesXeSo = HasPositiveCategorySignal(text, "xe số");
            bool likesConTay = HasPositiveCategorySignal(text, "côn tay");

            if (!likesXeGa && ContainsAny(text,
                "khong thich xe ga",
                "khong muon xe ga",
                "khong xe ga",
                "tru xe ga",
                "ne xe ga",
                "ghet xe ga",
                "dung xe ga",
                "dung goi y xe ga",
                "bo xe ga",
                "loai xe ga"))
            {
                result.ExcludedCategories.Add("xe ga");
            }

            if (!likesXeSo && ContainsAny(text,
                "khong thich xe so",
                "khong muon xe so",
                "khong xe so",
                "tru xe so",
                "ne xe so",
                "ghet xe so",
                "dung xe so",
                "dung goi y xe so",
                "bo xe so",
                "loai xe so"))
            {
                result.ExcludedCategories.Add("xe số");
            }

            if (!likesConTay && ContainsAny(text,
                "khong thich xe con",
                "khong muon xe con",
                "khong con tay",
                "tru con tay",
                "ne xe con",
                "ghet xe con",
                "khong thich con tay",
                "dung xe con",
                "dung con tay",
                "dung goi y con tay",
                "bo xe con",
                "bo con tay",
                "loai xe con",
                "loai con tay"))
            {
                result.ExcludedCategories.Add("côn tay");
            }
        }

        private static void ParseBrand(string text, ParsedIntent result)
        {
            var brandAlias = ResolveBrandAlias(text);
            if (!string.IsNullOrWhiteSpace(brandAlias) &&
                !result.ExcludedBrands.Contains(brandAlias))
            {
                result.Brand = brandAlias;
                return;
            }
            var fuzzyBrand = ResolveKnownBrandTypo(text);
            if (!string.IsNullOrWhiteSpace(fuzzyBrand) &&
                !result.ExcludedBrands.Contains(fuzzyBrand))
            {
                result.Brand = fuzzyBrand;
                return;
            }
            if (!result.ExcludedBrands.Contains("Honda") && HasWholeWord(text, "honda"))
            {
                result.Brand = "Honda";
                return;
            }

            if (!result.ExcludedBrands.Contains("Yamaha") && HasWholeWord(text, "yamaha"))
            {
                result.Brand = "Yamaha";
                return;
            }

            if (!result.ExcludedBrands.Contains("Suzuki") && HasWholeWord(text, "suzuki"))
            {
                result.Brand = "Suzuki";
                return;
            }

            if (!result.ExcludedBrands.Contains("SYM") && HasWholeWord(text, "sym"))
            {
                result.Brand = "SYM";
                return;
            }

            if (!result.ExcludedBrands.Contains("Piaggio") && HasWholeWord(text, "piaggio"))
            {
                result.Brand = "Piaggio";
            }
        }
        private static string? ResolveBrandAlias(string text)
        {
            if (ContainsAny(text, "hoda", "honđa", "hon da"))
                return "Honda";

            if (ContainsAny(text, "yamha", "yamah", "yaamaha"))
                return "Yamaha";

            if (ContainsAny(text, "szuki", "suzki", "susuki"))
                return "Suzuki";

            if (ContainsAny(text, "piago", "piagio"))
                return "Piaggio";

            return null;
        }
        private static void ParseExcludedBrand(string text, ParsedIntent result)
        {
            if (text.Contains("co phai") || text.Contains("phai khong"))
                return;

            var hasNegativePreference = HasNegativePreferenceSignal(text);
            var hasNegativeBrandScope = KnownBrands.Any(brand =>
                BrandInNegativeScope(text, Normalize(brand)));
            var hasAlternativeBrandRequest = KnownBrands.Any(brand =>
                BrandInAlternativeScope(text, Normalize(brand)));

            if (!hasNegativePreference && !hasNegativeBrandScope && !hasAlternativeBrandRequest)
                return;

            foreach (var brand in KnownBrands)

            {
                var normalizedBrand = Normalize(brand);

                if (BrandInAlternativeScope(text, normalizedBrand) ||
                    BrandInNegativeScope(text, normalizedBrand) ||
                    MentionedAfterNegativeSignal(text, normalizedBrand))
                {
                    result.ExcludedBrands.Add(brand);

                    if (string.Equals(result.Brand, brand, StringComparison.OrdinalIgnoreCase))
                        result.Brand = null;
                }
            }

        }
        private static bool IsFollowUpCompareQuestion(string text)
        {
            return ContainsAny(text,
                "xe nao re hon",
                "gia xe nao re hon",
                "mau nao re hon",
                "con nao re hon",
                "cai nao re hon",
                "xe nao dat hon",
                "gia xe nao dat hon",
                "xe nao tot hon",
                "xe nao on hon",
                "xe nao di xa tot hon",
                "xe nao di tot hon",
                "xe nao di xe tot hon",
                "xe nao dang mua hon");
        }
        private static void ParseTarget(string text, ParsedIntent result)
        {
            var targets = new List<string>();

            if (ContainsAny(text, "sinh vien", "hoc sinh"))
                targets.Add("sinh viên");

            if (HasExplicitFemaleSignal(text))
                targets.Add("nữ");

            if (HasExplicitMaleSignal(text))
                targets.Add("nam");

            if (targets.Contains("nữ") &&
                targets.Contains("nam") &&
                ContainsAny(text, "khong phai nu", "khong phai xe nu", "bot nu", "do nu"))
            {
                targets.RemoveAll(x => x == "nữ");
            }

            if (targets.Contains("nữ") &&
                targets.Contains("nam") &&
                ContainsAny(text, "khong phai nam", "khong phai xe nam", "bot nam", "do nam"))
            {
                targets.RemoveAll(x => x == "nam");
            }

            if (targets.Any())
                result.Target = string.Join(" ", targets.Distinct());

            result.PrefersFemaleStyle = targets.Contains("nữ");
            result.PrefersMaleStyle = targets.Contains("nam");
        }

        private static void ParseUseCases(string text, ParsedIntent result)
        {
            result.ForSchool = ContainsAny(text, "di hoc", "hoc hang ngay", "den truong");
            result.ForWork = ContainsAny(text,
                "di lam",
                "di cong so",
                "cong so",
                "di lam hang ngay",
                "chay grab",
                "chay dich vu",
                "dich vu",
                "di nhieu",
                "chay hang ngay");
            result.ForCity = ContainsAny(text, "di pho", "noi thanh", "do thi", "trong pho");
            result.ForTour = ContainsAny(text, "di tour", "duong dai", "di xa", "phuot");
        }

        private static void ParsePreferenceFeatures(string text, ParsedIntent result)
        {
            result.WantsEasyControl = ContainsAny(text,
                "de di",
                "de dieu khien",
                "de chong chan",
                "nhe",
                "gon",
                "linh hoat");

            result.WantsFuelSaving = ContainsAny(text,
    "tiet kiem xang",
    "it ton xang",
    "it hao xang",
    "an xang it",
    "do hao xang",
    "hao xang thap",
    "ben xang");

            result.WantsLargeStorage = ContainsAny(text,
                "cop rong",
                "de do",
                "chua do");

            if (ContainsAny(text, "ben", "it hong", "de bao duong", "de sua", "thuc dung"))
            {
                result.ForWork = true;
            }
        }

        private static void ParseHeightAndSeat(string text, ParsedIntent result)
        {
            result.HeightCm = ExtractHeightCm(text);

            if (result.HeightCm.HasValue && result.HeightCm.Value <= 150)
            {
                result.NeedsLowSeat = true;
                result.WantsEasyControl = true;
            }

            if (ContainsAny(text, "nguoi thap", "nho con"))
            {
                result.NeedsLowSeat = true;
                result.WantsEasyControl = true;
            }

            if (ContainsAny(text, "de chong chan", "yen thap"))
            {
                result.NeedsLowSeat = true;
                result.WantsEasyControl = true;
            }
        }

        private static void ParseStyles(string text, ParsedIntent result)
        {
            if (ContainsAny(text, "the thao", "nang dong"))
                result.RequestedStyles.Add("sporty");

            if (ContainsAny(text, "thanh lich", "nhe nhang", "sang", "dep", "dep hon"))
                result.RequestedStyles.Add("elegant");

            if (ContainsAny(text, "ca tinh", "manh me", "ham ho"))
                result.RequestedStyles.Add("aggressive");

            if (ContainsAny(text, "nho gon", "gon", "linh hoat"))
                result.RequestedStyles.Add("compact");
        }

        private async Task ParseMentionedProductsAsync(string text, ParsedIntent result)
        {
            var matches = new List<(int Index, string DisplayName)>();

            foreach (var product in KnownProducts)
            {
                var matchIndex = IndexOfWholePhrase(text, product);
                if (matchIndex >= 0 && ProductAliasMap.TryGetValue(product, out var displayName))
                {
                    matches.Add((matchIndex, displayName));
                }
            }

            if (matches.Count < 2)
            {
                foreach (var inferred in ExtractProductsFromCompareFragments(text))
                {
                    var idx = text.IndexOf(Normalize(inferred), StringComparison.OrdinalIgnoreCase);
                    matches.Add((idx < 0 ? int.MaxValue : idx, inferred));
                }
            }

            result.MentionedProducts = matches
                .OrderBy(x => x.Index)
                .Select(x => x.DisplayName)
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var resolvedFromDb = await _productNameResolver.ResolveMentionedProductNamesAsync(text);

            foreach (var productName in resolvedFromDb)
            {
                if (!result.MentionedProducts.Contains(productName, StringComparer.OrdinalIgnoreCase))
                {
                    result.MentionedProducts.Add(productName);
                }
            }
        }
        private static void ParseExcludedProducts(string text, ParsedIntent result)
        {
            if (string.IsNullOrWhiteSpace(text))
                return;

            if (result.MentionedProducts == null || result.MentionedProducts.Count == 0)
                return;

            bool hasNegativeSignal = HasNegativePreferenceSignal(text);

            if (!hasNegativeSignal)
                return;

            foreach (var product in result.MentionedProducts)
            {
                if (!string.IsNullOrWhiteSpace(product))
                {
                    result.ExcludedProducts.Add(product);
                }
            }

            result.IsDirectProductLookup = false;
            result.LookupTargetType = null;
            result.LookupField = null;

            result.IntentType = "refine";
            result.IsFollowUp = true;
            result.FollowUpType = "exclude_product";
            result.HasDeterministicProductIntent = true;
        }
        private static int IndexOfWholePhrase(string text, string phrase)
        {
            if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(phrase))
                return -1;

            var pattern = $@"(?<!\w){Regex.Escape(phrase)}(?!\w)";
            var match = Regex.Match(text, pattern, RegexOptions.IgnoreCase);
            return match.Success ? match.Index : -1;
        }

        private static List<string> ExtractProductsFromCompareFragments(string text)
        {
            var results = new List<string>();
            if (string.IsNullOrWhiteSpace(text))
                return results;

            var normalized = text.Trim();
            var connectorPattern = @"\b(?:so voi|voi|va|hay)\b";
            var parts = Regex.Split(normalized, connectorPattern, RegexOptions.IgnoreCase)
                .Select(x => x.Trim())
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .ToList();

            foreach (var part in parts)
            {
                foreach (var alias in KnownProducts)
                {
                    if (IndexOfWholePhrase(part, alias) >= 0 && ProductAliasMap.TryGetValue(alias, out var displayName))
                    {
                        results.Add(displayName);
                    }
                }
            }

            return results
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        private static bool LooksLikeContextDependentFollowUp(string text, ParsedIntent result)
        {
            if (string.IsNullOrWhiteSpace(text) || result == null)
                return false;

            bool hasReferenceSignal = ContainsAny(text,
                "thi sao",
                "the con",
                "vay con",
                "con nay",
                "con do",
                "mau nay",
                "mau do",
                "xe nay",
                "xe do",
                "trong nhom nay",
                "trong may mau nay",
                "mau nao",
                "xe nao");

            bool startsLikeFollowUp =
                text.StartsWith("con ") ||
                text.StartsWith("neu ") ||
                text.StartsWith("uu tien ") ||
                text.StartsWith("chi lay ") ||
                text.StartsWith("bo ") ||
                text.StartsWith("loai ") ||
                text.StartsWith("doi sang ") ||
                text.StartsWith("giam xuong ") ||
                text.StartsWith("len ");

            return hasReferenceSignal || startsLikeFollowUp || result.IsFollowUp;
        }
        private static void ParseComparisonFeature(string text, ParsedIntent result)
        {
            if (ContainsAny(text, "may khoe", "khoe hon", "manh hon", "boc hon", "may manh"))
            {
                result.ComparisonFeature = "power";
                return;
            }
            if (ContainsAny(text, "cop rong", "de do", "chua do"))
            {
                result.ComparisonFeature = "storage";
                return;
            }

            if (ContainsAny(text,
    "tiet kiem xang",
    "it ton xang",
    "it hao xang",
    "an xang it",
    "do hao xang") ||
    LooksLikeFuelSavingCompare(text))
            {
                result.ComparisonFeature = "fuel_saving";
                result.WantsFuelSaving = true;
                return;
            }

            if (ContainsAny(text, "de chong chan", "yen thap", "nguoi thap", "nho con"))
            {
                result.ComparisonFeature = "low_seat";
                return;
            }

            if (HasExplicitFemaleSignal(text))
            {
                result.ComparisonFeature = "female_fit";
                return;
            }

            if (ContainsAny(text, "di em", "em hon", "vanh em", "ngoi em"))
            {
                result.ComparisonFeature = "ride_comfort";
                return;
            }

            if (ContainsAny(text, "thuc dung", "on dinh", "de dung hang ngay", "di lam", "cong so"))
            {
                result.ComparisonFeature = "work_fit";
                return;
            }

            if (ContainsAny(text, "di hoc", "sinh vien"))
            {
                result.ComparisonFeature = "school_fit";
            }
        }

        private static bool LooksLikeBudgetFragment(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return false;

            return Regex.IsMatch(text,
                       @"\b(tam|khoang|quanh)\s*\d+([.,]\d+)?\s*(trieu|tr|cu|chai)\b",
                       RegexOptions.IgnoreCase)
                   || Regex.IsMatch(text,
                       @"^(duoi|tren|toi da|khong qua|it nhat|tro len)\s*\d+([.,]\d+)?\s*(trieu|tr|cu|chai)\b",
                       RegexOptions.IgnoreCase)
                   || Regex.IsMatch(text,
                       @"^\d+([.,]\d+)?\s*(trieu|tr|cu|chai)\b",
                       RegexOptions.IgnoreCase);
        }
        private static bool LooksLikeFuelSavingCompare(string text)
        {
            text = Normalize(text);

            return ContainsAny(text,
                "xe nao tiet kiem hon",
                "mau nao tiet kiem hon",
                "con nao tiet kiem hon",
                "cai nao tiet kiem hon",
                "tiet kiem hon");
        }
        private static bool HasExplicitFemaleSignal(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return false;

            return Regex.IsMatch(text, @"(^|\s)(nu)(\s|$)", RegexOptions.IgnoreCase)
                || text.Contains("cho nu")
                || text.Contains("xe nu")
                || text.Contains("hop nu")
                || text.Contains("nu tinh")
                || text.Contains("phu nu");
        }

        private static bool HasExplicitMaleSignal(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return false;

            return Regex.IsMatch(text, @"(^|\s)(nam)(\s|$)", RegexOptions.IgnoreCase)
                || text.Contains("cho nam")
                || text.Contains("xe nam")
                || text.Contains("hop nam")
                || text.Contains("nam tinh");
        }

        private static bool HasPositiveCategorySignal(string text, string category)
        {
            if (string.IsNullOrWhiteSpace(text))
                return false;

            return category switch
            {
                "xe ga" => ContainsAny(text,
                    "thich xe ga",
                    "muon xe ga",
                    "uu tien xe ga",
                    "xe ga di",
                    "chon xe ga",
                    "lay xe ga"),
                "xe số" => ContainsAny(text,
                    "thich xe so",
                    "muon xe so",
                    "uu tien xe so",
                    "xe so di",
                    "chon xe so",
                    "lay xe so"),
                "côn tay" => ContainsAny(text,
                    "thich con tay",
                    "muon con tay",
                    "uu tien con tay",
                    "xe con di",
                    "chon con tay",
                    "lay con tay"),
                _ => false
            };
        }

        private static int? ExtractHeightCm(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return null;

            var patterns = new[]
            {
                @"cao\s*(\d{3})\s*cm",
                @"(\d{3})\s*cm",
                @"1m(\d{2})",
                @"m(\d{2})"
            };

            foreach (var pattern in patterns)
            {
                var match = Regex.Match(text, pattern, RegexOptions.IgnoreCase);
                if (!match.Success)
                    continue;

                if (pattern == @"1m(\d{2})" || pattern == @"m(\d{2})")
                {
                    if (int.TryParse(match.Groups[1].Value, out var sub))
                        return 100 + sub;
                }
                else
                {
                    if (int.TryParse(match.Groups[1].Value, out var cm) && cm >= 120 && cm <= 220)
                        return cm;
                }
            }

            return null;
        }
        private static bool LooksLikeExplicitProductListRequest(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return false;

            text = Normalize(text);

            bool hasRecommendationCue = ContainsAny(text,
                "tu van",
                "goi y",
                "phu hop",
                "nen mua",
                "chon xe",
                "chon cho",
                "tim xe phu hop",
                "xe nao tot",
                "xe nao hop",
                "dang mua",
                "nen chon");

            bool hasBudgetOrNeedCue =
     Regex.IsMatch(text, @"\d+", RegexOptions.IgnoreCase) ||
     ContainsAny(text,
         "trieu",
         "khoang",
         "tam ",
         "duoi",
         "tren",
         "toi da",
         "it nhat",
         "cho nam",
         "cho nu",
         "di hoc",
         "di lam",
         "di pho",
         "di tour",
         "di xa",
         "tiet kiem xang",
         "cop rong",
         "de di",
         "de lai",
         "de chong chan",
         "may khoe",
         "cao cap",
         "gia re");

            // Có nhu cầu tư vấn / ngân sách / tiêu chí rõ thì KHÔNG coi là catalog list
            if (hasRecommendationCue || hasBudgetOrNeedCue)
                return false;

            bool asksAllCatalog = ContainsAny(text,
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
                "ben shop co xe gi",
                "co nhung xe gi",
                "co nhung xe nao",
                "co xe nao",
                "co xe gi",
                "liet ke xe",
                "danh sach xe",
                "tat ca xe",
                "toan bo xe",
                "cho xem xe",
                "xem cac xe",
                "xem danh sach xe");

            bool asksBrandList = ContainsAny(text,
                "co cac hang nao",
                "co nhung hang nao",
                "co hang nao",
                "shop co hang gi",
                "shop co hang nao",
                "ben minh co hang gi",
                "ben minh co hang nao",
                "cac hang xe",
                "danh sach hang",
                "liet ke hang",
                "hang xe nao",
                "nhung hang nao");

            bool asksBrandProducts =
                Regex.IsMatch(text, @"\b(honda|yamaha|suzuki|sym|piaggio)\b\s+(co\s+)?(xe|mau|san pham)\s+(nao|gi)\b", RegexOptions.IgnoreCase) ||
                Regex.IsMatch(text, @"\b(liet ke|danh sach|cho xem|xem)\s+(xe|mau|san pham)\s+(honda|yamaha|suzuki|sym|piaggio)\b", RegexOptions.IgnoreCase) ||
                Regex.IsMatch(text, @"\bxe\s+(honda|yamaha|suzuki|sym|piaggio)\b", RegexOptions.IgnoreCase) ||
                Regex.IsMatch(text, @"\b(honda|yamaha|suzuki|sym|piaggio)\s+co\s+xe\s+nao\b", RegexOptions.IgnoreCase);

            bool asksCategoryProducts =
                ContainsAny(text,
                    "cho xem xe tay ga",
                    "cho xem xe ga",
                    "cho xem xe so",
                    "cho xem xe con tay",
                    "liet ke xe tay ga",
                    "liet ke xe ga",
                    "liet ke xe so",
                    "liet ke xe con tay",
                    "danh sach xe tay ga",
                    "danh sach xe ga",
                    "danh sach xe so",
                    "danh sach xe con tay",
                    "xe so cua shop",
"xe ga cua shop",
"xe tay ga cua shop",
"xe con tay cua shop",

"shop co xe so",
"shop co xe ga",
"shop co xe tay ga",
"shop co xe con tay",

"co xe so khong",
"co xe ga khong",
"co xe tay ga khong",
"co xe con tay khong") ||
               Regex.IsMatch(text,
    @"^xe\s+(tay ga|ga|so|con tay)(\s+cua\s+shop)?$",
    RegexOptions.IgnoreCase);

            return asksAllCatalog || asksBrandList || asksBrandProducts || asksCategoryProducts;
        }
        private static bool LooksLikeProductSearch(string text, ParsedIntent result)
        {
            if (result.IsDirectProductLookup || result.IsOrderLookup || result.IsGreeting || result.IsOutOfScope)
                return false;
            if (LooksLikeExplicitProductListRequest(text))
                return true;
            bool hasHardSearchConstraint =
                !string.IsNullOrWhiteSpace(result.Brand)
                || !string.IsNullOrWhiteSpace(result.Category)
                || result.PriceMin.HasValue
                || result.PriceMax.HasValue
                || result.TargetPrice.HasValue;

            bool hasDirectLookupPhrase = !string.IsNullOrWhiteSpace(result.LookupField);
            if (hasDirectLookupPhrase)
                return false;

            bool hasHumanNeed =
                !string.IsNullOrWhiteSpace(result.Target)
                || result.ForSchool
                || result.ForWork
                || result.ForCity
                || result.ForTour
                || result.WantsEasyControl
                || result.WantsFuelSaving
                || result.WantsLargeStorage
                || result.NeedsLowSeat
                || result.RequestedStyles.Count > 0;

            bool hasRecommendationCue =
                ContainsAny(text,
                    "tu van",
                    "goi y",
                    "phu hop",
                    "nen mua",
                    "xe nao",
                    "cho nu",
                    "cho nam",
                    "sinh vien",
                    "di hoc",
                    "di lam",
                    "tiet kiem xang",
                    "cop rong",
                    "de chong chan");
            if (hasHardSearchConstraint && (hasHumanNeed || hasRecommendationCue))
                return false;

            return hasHardSearchConstraint;
        }
        private static bool LooksLikeImplicitCompareBetweenProducts(string text, ParsedIntent result)
        {
            if (result?.MentionedProducts == null)
                return false;

            var productCount = result.MentionedProducts
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();

            if (productCount < 2)
                return false;

            return ContainsAny(text,
                " voi ",
                " với ",
                " va ",
                " và ",
                " hay ",
                " so voi ",
                " so sánh",
                " so sanh",
                "khac nhau",
                "khác nhau");
        }
        private static bool LooksLikeOpenRecommendation(string text, ParsedIntent result)
        {
            if (result.IsDirectProductLookup || result.IsOrderLookup || result.IsGreeting || result.IsOutOfScope)
                return false;

            bool hasHardSearchConstraint =
                result.TargetPrice.HasValue
                || result.PriceMin.HasValue
                || result.PriceMax.HasValue
                || !string.IsNullOrWhiteSpace(result.Brand)
                || !string.IsNullOrWhiteSpace(result.Category);

            bool hasHumanNeed =
                !string.IsNullOrWhiteSpace(result.Target)
                || result.ForSchool
                || result.ForWork
                || result.ForCity
                || result.ForTour
                || result.WantsEasyControl
                || result.WantsFuelSaving
                || result.WantsLargeStorage
                || result.NeedsLowSeat
                || result.RequestedStyles.Count > 0;

            bool hasRecommendationCue =
                ContainsAny(text,
                    "tu van",
                    "goi y",
                    "phu hop",
                    "nen mua",
                    "xe nao",
                    "cho nu",
                    "cho nam",
                    "sinh vien",
                    "di hoc",
                    "di lam",
                    "tiet kiem xang",
                    "cop rong",
                    "de chong chan");

            bool isHardFilterOnly = hasHardSearchConstraint && !hasHumanNeed && !hasRecommendationCue;
            if (isHardFilterOnly)
                return false;

            return (hasHumanNeed && hasHardSearchConstraint) || hasRecommendationCue || hasHumanNeed;
        }
        private static bool LooksLikeChangeProductIntent(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return false;

            return ContainsAny(text,
                "doi mau khac",
                "doi con khac",
                "doi xe khac",
                "mau khac",
                "con khac",
                "xe khac",
                "khac xem",
                "khac di",
                "mau nao khac",
                "con nao khac",
                "xe nao khac",
                "goi y mau khac",
                "goi y con khac",
                "con lua chon nao khac",
                "lua chon khac");
        }
        private static bool IsExplicitCompareIntent(
      string text,
      int mentionedProductCount,
      string? comparisonFeature)
        {
            if (string.IsNullOrWhiteSpace(text))
                return false;

            if (ContainsAny(text,
                "khong thich",
                "khong muon",
                "khong lay",
                "khong chon",
                "ghet",
                "ne ",
                "bo ",
                "loai"))
            {
                return false;
            }

            bool hasExplicitCompareVerb = ContainsAny(text,
                "so sanh",
                "so voi",
                "khac nhau",
                "uu nhuoc diem",
                "ưu nhược điểm");

            if (hasExplicitCompareVerb)
                return mentionedProductCount >= 2;

            if (mentionedProductCount < 2)
                return false;

            bool hasComparePhrase =
                Regex.IsMatch(text, @"\b(nao hon|tot hon|re hon|dat hon|rong hon|thap hon|nhe hon|em hon|hop hon|gon hon)\b",
                    RegexOptions.IgnoreCase);

            return !string.IsNullOrWhiteSpace(comparisonFeature) && hasComparePhrase;
        }
        private static bool IsRefineIntent(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return false;

            return ContainsAny(text,
                "khong thich",
                "khong muon",
                "dung",
                "ne",
                "ghet",
                "uu tien",
                "bot",
                "them dieu kien")
                || text.StartsWith("uu tien ")
                || text.StartsWith("né ")
                || text.StartsWith("ne ")
                || text.StartsWith("khong thich ")
                || text.StartsWith("khong muon ");
        }

        private static bool IsSwitchBrandIntent(string text, string? detectedBrand)
        {
            if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(detectedBrand))
                return false;

            var normalizedBrand = NormalizeBrandForText(detectedBrand);

            if (string.Equals(text.Trim(), normalizedBrand, StringComparison.OrdinalIgnoreCase))
                return true;

            if (Regex.IsMatch(text, $@"\b(co|có|con|còn)\s+{Regex.Escape(normalizedBrand)}\s*(khong|không)?\b", RegexOptions.IgnoreCase))
                return true;

            if (Regex.IsMatch(text, $@"\b{Regex.Escape(normalizedBrand)}\s+(co|có|con|còn)\s*(khong|không)?\b", RegexOptions.IgnoreCase))
                return true;

            if (Regex.IsMatch(text, $@"\b(doi sang|đổi sang|chuyen sang|chuyển sang|sang)\s+{Regex.Escape(normalizedBrand)}\b", RegexOptions.IgnoreCase))
                return true;
            
            if (Regex.IsMatch(text, $@"\b{Regex.Escape(normalizedBrand)}\s+(thi sao|thì sao|duoc khong|được không|on khong|ổn không)\b", RegexOptions.IgnoreCase))
                return true;

            return false;
        }

        private static bool IsRecommendationFollowUpIntent(string text, ParsedIntent result)
        {
            if (result.MentionedProducts.Count >= 2)
                return false;

            bool hasComparativeTone = ContainsAny(text,
                "hon",
                "nao hon",
                "tot hon",
                "hop hon",
                "rong hon",
                "thap hon",
                "em hon",
                "gon hon",
                "nhe hon",
                "re hon",
                "dat hon",
                "dep hon",
                "thi sao",
                "neu",
                "uu tien",
                "chi lay",
                "bo ",
                "loai khac",
                "xe khac",
                "mau khac",
                "tang budget",
                "them ngan sach");

            bool hasFeature =
                !string.IsNullOrWhiteSpace(result.ComparisonFeature)
                || result.WantsLargeStorage
                || result.WantsFuelSaving
                || result.NeedsLowSeat
                || result.WantsEasyControl
                || result.ForWork
                || result.ForSchool
                || result.RequestedStyles.Any()
                || !string.IsNullOrWhiteSpace(result.Brand)
                || !string.IsNullOrWhiteSpace(result.Category)
                || result.PriceMin.HasValue
                || result.PriceMax.HasValue
                || result.TargetPrice.HasValue;

            bool looksLikeShortFollowUp =
                text.StartsWith("neu ") ||
                text.StartsWith("uu tien ") ||
                text.StartsWith("chi lay ") ||
                text.StartsWith("bo ") ||
                text.StartsWith("con ") ||
                text.StartsWith("the ") ||
                text.StartsWith("vay ") ||
                text.StartsWith("doi sang ") ||
                text.StartsWith("giam xuong ") ||
                text.StartsWith("len ");

            bool budgetOnlyFragment =
                LooksLikeBudgetFragment(text) &&
                (looksLikeShortFollowUp || text.StartsWith("quanh ") || text.StartsWith("tam ") || text.StartsWith("khoang "));

            return (hasComparativeTone && hasFeature) || budgetOnlyFragment;
        }

        private static bool ContainsAny(string text, params string[] keywords)
        {
            return keywords.Any(k => text.Contains(k, StringComparison.Ordinal));
        }

        private static string Normalize(string input)
        {
            var text = input.Trim().ToLowerInvariant();
            text = RemoveVietnameseSigns(text);
            text = Regex.Replace(text, @"\s+", " ");
            return text;
        }

        private static bool HasWholeWord(string text, string word)
        {
            return Regex.IsMatch(
                text,
                $@"(?<!\p{{L}}|\p{{N}}){Regex.Escape(word)}(?!\p{{L}}|\p{{N}})",
                RegexOptions.IgnoreCase);
        }

        private static bool HasWholePhrase(string text, string phrase)
        {
            return Regex.IsMatch(
                text,
                $@"(?<!\p{{L}}|\p{{N}}){Regex.Escape(phrase)}(?!\p{{L}}|\p{{N}})",
                RegexOptions.IgnoreCase);
        }

        private static bool BrandInNegativeScope(string text, string brand)
        {
            if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(brand))
                return false;

            return Regex.IsMatch(
                text,
                $@"\b(khong|tru|ne|dung|bo|loai)\b[^,.!?;]{{0,60}}\b{Regex.Escape(brand)}\b",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        private static bool BrandInAlternativeScope(string text, string brand)
        {
            if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(brand))
                return false;

            return Regex.IsMatch(
                text,
                $@"\b(co\s+)?(xe|mau|con|lua chon|phuong an)(\s+nao)?\s+khac\s+{Regex.Escape(brand)}\b",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
                || Regex.IsMatch(
                    text,
                    $@"\b(tu van|goi y|chon|tim)\s+(xe|mau|con)?\s*khac[^,.!?;]{{0,40}}\b{Regex.Escape(brand)}\b",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
                || Regex.IsMatch(
                    text,
                    $@"\bkhac\s+{Regex.Escape(brand)}(\s+(di|nua|xem|thu))?\b",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        private static bool LooksLikeSemanticRecommendationPhrase(string text, ParsedIntent result)
        {
            if (string.IsNullOrWhiteSpace(text) || result.MentionedProducts.Any())
                return false;

            bool hasConnector =
                text.Contains(" nhung ") ||
                text.Contains(" ma ") ||
                text.Contains(" uu tien ") ||
                text.Contains(" muon ") ||
                text.Contains(" can ") ||
                text.Contains(" khong thich ") ||
                text.Contains(" khong muon ");

            bool hasVehicleNeed =
                !string.IsNullOrWhiteSpace(result.Category) ||
                !string.IsNullOrWhiteSpace(result.Target) ||
                result.ForSchool ||
                result.ForWork ||
                result.ForCity ||
                result.ForTour ||
                result.PriceMin.HasValue ||
                result.PriceMax.HasValue ||
                result.TargetPrice.HasValue ||
                result.WantsFuelSaving ||
                result.WantsLargeStorage ||
                result.WantsEasyControl ||
                result.NeedsLowSeat ||
                result.RequestedStyles.Any() ||
                result.ExcludedBrands.Any() ||
                result.ExcludedCategories.Any() ||
                ContainsAny(text,
                    "xe ga",
                    "xe so",
                    "con tay",
                    "may khoe",
                    "tiet kiem xang",
                    "di hoc",
                    "di lam",
                    "cho nu",
                    "xe nu",
                    "hop nu",
                    "gia re");

            return hasVehicleNeed && (hasConnector || text.StartsWith("xe "));
        }

        private static bool MatchesWholeText(string text, params string[] options)
        {
            var trimmed = (text ?? string.Empty).Trim();
            return options.Any(x => string.Equals(trimmed, x, StringComparison.OrdinalIgnoreCase));
        }

        private static string NormalizeBrandForText(string brand)
        {
            return Normalize(brand).Trim();
        }

        private static string RemoveVietnameseSigns(string text)
        {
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

            var chars = text.Select(c => map.ContainsKey(c) ? map[c] : c).ToArray();
            return new string(chars);
        }
        
        private static void ParseAck(string text, ParsedIntent result)
        {
            if (text is "ok" or "oke" or "oki" or "ừ" or "uhm" or "dạ" or "da" or "rồi" or "roi")
            {
                result.IsAck = true;
                result.IntentType = "unknown";
            }

        }
        private static bool HasNegativePreferenceSignal(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return false;

            if (IsQuestionNegativeParticle(text))
                return false;

            return HasTrueNegativePreferenceSignal(text);
        }
        private static bool IsQuestionNegativeParticle(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return false;

            return Regex.IsMatch(text,
                @"\b(co|con|con hang|ton kho|het hang|ban|shop co|cua hang co)\b.*\b(khong|ko|k)\b",
                RegexOptions.IgnoreCase)
                ||
                Regex.IsMatch(text,
                @"\b(khong|ko|k)\b\s*$",
                RegexOptions.IgnoreCase);
        }

        private static bool HasTrueNegativePreferenceSignal(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return false;

            return Regex.IsMatch(text,
                @"\b(khong thich|khong muon|khong lay|khong chon|khong can|ko thich|ko muon|k thich|k muon|ghet|ne|bo|loai|loai ra|bo qua|tru|ngoai tru|mien khong|mien la khong|khong phai|khong la)\b",
                RegexOptions.IgnoreCase);
        }
        private static bool MentionedAfterNegativeSignal(string text, string keyword)
        {
            if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(keyword))
                return false;

            var normalizedKeyword = Normalize(keyword);

            var negativeWords =
     @"khong thich|khong muon|khong lay|khong chon|khong can|ko thich|ko muon|k thich|k muon|ghet|ne|bo|loai|loai ra|bo qua|tru|ngoai tru|mien khong|mien la khong|khong phai|khong la";

            return Regex.IsMatch(text,
                $@"\b({negativeWords})\b\s+\b{Regex.Escape(normalizedKeyword)}\b",
                RegexOptions.IgnoreCase)
                ||
                Regex.IsMatch(text,
                $@"\b{Regex.Escape(normalizedKeyword)}\b\s+\b({negativeWords})\b",
                RegexOptions.IgnoreCase);
        }
        private static void ParseNoise(string text, ParsedIntent result)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                result.IsNoise = true;
                result.IntentType = "unknown";
                return;
            }

            if (Regex.IsMatch(text, @"^[.,?!_/@#$%^&*()+=-]+$"))
            {
                result.IsNoise = true;
                result.IntentType = "unknown";
                return;
            }

            if (Regex.IsMatch(text, @"^0\d{8,9}$"))
            {
                return;
            }

            if (Regex.IsMatch(text, @"^[a-z0-9]{4,}$"))
            {
                bool knownUsefulToken =
                    text.Contains("vision") ||
                    text.Contains("winner") ||
                    text.Contains("blade") ||
                    text.Contains("honda") ||
                    text.Contains("yamaha") ||
                    text.Contains("gia") ||
                    text.Contains("xe") ||
                    text.Contains("don") ||
                    text.Contains("air") ||
                    text.Contains("latte") ||
                  text.Contains("future") ||
text.Contains("wave") ||
text.Contains("vespa") ||
text.Contains("primavera") ||
text.Contains("piaggio");

                if (!knownUsefulToken)
                {
                    result.IsNoise = true;
                    result.IntentType = "unknown";
                }
            }
        }
        private static void ApplyProductMentionSafety(string text, ParsedIntent result)
        {
            if (result == null || result.MentionedProducts == null)
                return;

            bool hasRecommendationCue = ContainsAny(text,
                "tu van",
                "goi y",
                "nen mua",
                "phu hop",
                "xe nao",
                "chon xe",
                "mua xe");

            bool hasCompareCue = ContainsAny(text,
                "so sanh",
                "so voi",
                "khac nhau",
                "uu nhuoc",
                "cai nao hon",
                "xe nao hon",
                "mau nao hon",
                "tot hon",
                "hop hon");

            bool hasLookupCue = ContainsAny(text,
     "gia",
     "bao nhieu",
     "con hang",
     "con khong",
     "co khong",
     "ton kho",
     "chi tiet",
     "thong tin",
     "bao nhieu cc",
     "phan khoi",
     "dung tich");

            if (hasCompareCue)
            {
                result.IsDirectProductLookup = false;
                result.LookupField = null;
                result.LookupTargetType = null;
                return;
            }

            if (hasRecommendationCue && result.MentionedProducts.Count == 1)
            {
                result.IsDirectProductLookup = true;
                result.LookupField = "detail";
                result.LookupTargetType = "product";
                result.IntentType = "product_lookup";
                result.RouteFlow = ChatFlowType.ProductLookup;
                result.HasDeterministicProductIntent = true;
                return;
            }

            if (hasRecommendationCue)
            {
                result.IsDirectProductLookup = false;
                result.LookupField = null;
                result.LookupTargetType = null;
                return;
            }

            if (!hasLookupCue && result.MentionedProducts.Count > 1)
            {
                result.IsDirectProductLookup = false;
                result.LookupField = null;
                result.LookupTargetType = null;
            }
        }
        private static bool LooksLikeRecommendationRetryRequest(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return false;

            if (LooksLikeRestartRecommendationRequest(text))
                return false;

            return ContainsAny(text,
                "tu van lai",
                "goi y lai",
                "chon lai",
                "loc lai",
                "tim lai");
        }

        private static bool LooksLikeRestartRecommendationRequest(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return false;

            return ContainsAny(text,
                "tu van lai tu dau",
                "goi y lai tu dau",
                "chon lai tu dau",
                "loc lai tu dau",
                "tim lai tu dau",
                "lam lai tu dau",
                "bat dau lai",
                "quay lai tu dau",
                "bo tieu chi cu",
                "bo dieu kien cu",
                "bo cai cu",
                "bo cai truoc",
                "reset");
        }
        private static bool LooksLikeCompareWithBrandOnly(string text, ParsedIntent result)
        {
            if (string.IsNullOrWhiteSpace(text) || result == null)
                return false;

            bool hasCompareSignal =
                text.Contains("so sanh") ||
                text.Contains("so voi") ||
                text.Contains("voi") ||
                text.Contains("khac nhau");

            bool hasOneProduct =
                result.MentionedProducts != null &&
                result.MentionedProducts
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Count() == 1;

            bool hasBrand =
                !string.IsNullOrWhiteSpace(result.Brand);

            return hasCompareSignal && hasOneProduct && hasBrand;
        }
        private static bool LooksLikeOrdinalCompareIntent(string text, ParsedIntent result)
        {
            if (string.IsNullOrWhiteSpace(text))
                return false;

            bool hasCompareVerb =
                text.Contains("so sanh") ||
                text.Contains("so voi") ||
                text.Contains("voi") ||
                text.Contains("xe nao") ||
                text.Contains("mau nao") ||
                text.Contains("con nao");

            bool hasOrdinalReference = HasOrdinalProductReference(text);

            bool hasNamedProduct =
                result.MentionedProducts != null &&
                result.MentionedProducts.Count >= 1;

            return hasCompareVerb && hasOrdinalReference && hasNamedProduct;
        }
        private static bool HasOrdinalProductReference(string text)
        {
            return Regex.IsMatch(text, @"\b(xe|mau|con)\s*(thu\s*)?(1|2|3|4|5)\b", RegexOptions.IgnoreCase)
                || ContainsAny(text,
                    "xe dau tien",
                    "mau dau tien",
                    "con dau tien",

                    "xe thu nhat",
                    "mau thu nhat",
                    "con thu nhat",

                    "xe thu hai",
                    "mau thu hai",
                    "con thu hai",

                    "xe thu ba",
                    "mau thu ba",
                    "con thu ba",

                    "xe thu tu",
                    "mau thu tu",
                    "con thu tu",

                    "xe thu nam",
                    "mau thu nam",
                    "con thu nam");
        }
        private static string? ResolveKnownBrandTypo(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return null;

            var tokens = text
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim())
                .Where(x => x.Length >= 3)
                .ToList();

            var typoMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["hoda"] = "Honda",
                ["honad"] = "Honda",
                ["hond"] = "Honda",
                ["honda"] = "Honda",

                ["yamha"] = "Yamaha",
                ["yamah"] = "Yamaha",
                ["yamaa"] = "Yamaha",
                ["yamaha"] = "Yamaha",

                ["suzki"] = "Suzuki",
                ["suzuki"] = "Suzuki",

                ["piago"] = "Piaggio",
                ["piagio"] = "Piaggio",
                ["piaggio"] = "Piaggio"
            };

            foreach (var token in tokens)
            {
                if (typoMap.TryGetValue(token, out var brand))
                    return brand;
            }

            return null;
        }
        private static bool HasProductReferencePronoun(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return false;

            return ContainsAny(text,
                "xe nay",
                "xe do",
                "xe kia",
                "mau nay",
                "mau do",
                "mau kia",
                "con nay",
                "con do",
                "con kia",
                "no ");
        }
        private static bool LooksLikeBrandCatalogSearchRequest(string text, ParsedIntent result)
        {
            if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(result.Brand))
                return false;

            return ContainsAny(text,
                "con honda", "còn honda",
                "con yamaha", "còn yamaha",
                "con suzuki", "còn suzuki",
                "con sym", "còn sym",
                "con piaggio", "còn piaggio",
                "honda nao", "yamaha nao", "suzuki nao", "sym nao", "piaggio nao",
                "cho xem them honda", "cho xem thêm honda",
                "cho xem them yamaha", "cho xem thêm yamaha",
                "cho xem them suzuki", "cho xem thêm suzuki",
                "cho xem them sym", "cho xem thêm sym",
                "cho xem them piaggio", "cho xem thêm piaggio");
        }
        private static string? InferProductAttributeLookupField(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return null;

            if (ContainsAny(text, "abs", "phanh abs", "chong bo cung phanh"))
                return "abs";

            if (ContainsAny(text, "may khoe", "dong co khoe", "boc khong", "chay khoe", "khoe khong"))
                return "engine_strength";
            if (ContainsAny(text,
     "hop voi ai",
    "hop nu",
    "hop voi nu",
    "phu hop voi nu",
    "phu hop cho nu",
    "cho nu khong",
    "phu hop voi ai",
    "danh cho ai",
    "ai nen mua",
    "ai nen di",
    "phu hop doi tuong nao",
    "doi tuong nao phu hop"))
            {
                return "suitability";
            }
            if (ContainsAny(text,
     "hang gi",
     "hang nao",
     "cua hang nao",
     "thuoc hang nao",
     "xe ben tren la hang gi",
     "xe tren la hang gi",
     "xe nay la hang gi",
     "mau nay la hang gi"))
            {
                return "brand";
            }

            if (ContainsAny(text, "loai xe gi", "dong xe gi", "loai gi", "dong gi"))
                return "category";

            if (!LooksLikePickBestRequest(text) &&
     !ContainsAny(text, "chon mau nao", "chot mau nao", "lay mau nao", "mau nao nen lay") &&
     ContainsAny(text, "mau gi", "co mau", "mau sac", "mau xe"))
            {
                return "color";
            }

            return null;
        }
        private static bool TryBuildSimpleRefinementIntent(string text, ParsedIntent result)
        {
            if (string.IsNullOrWhiteSpace(text))
                return false;

            bool hasExclude =
                result.ExcludedBrands.Any() ||
                result.ExcludedProducts.Any() ||
                result.ExcludedCategories.Any();

            bool hasSoftRefinement =
                ContainsAny(text,
                    "dep hon",
                    "xe dep hon",
                    "may khoe hon",
                    "may khoe",
                    "khoe hon",
                    "manh hon",
                    "boc hon",
                    "em hon",
                    "tiet kiem xang hon",
                    "tiet kiem xang",
                    "it hao xang hon",
                    "cop rong hon",
                    "cop rong",
                    "de di hon",
                    "de chong chan hon",
                    "ben hon",
                    "nhe hon",
                    "gon hon");

            bool hasSimpleBudgetFollowUp =
                LooksLikeBudgetFragment(text) &&
                (
                    text.StartsWith("khoang ") ||
                    text.StartsWith("tam ") ||
                    text.StartsWith("quanh ") ||
                    text.Contains("cung duoc") ||
                    text.Contains("cũng được")
                );

            if (!hasExclude && !hasSoftRefinement && !hasSimpleBudgetFollowUp)
                return false;

            if (hasExclude && result.HasFreshConsultationSignal)
                return false;

            result.IntentType = "refine";
            result.RouteFlow = ChatFlowType.Refinement;
            result.IsFollowUp = true;
            result.KeepConstraints = true;
            result.HasFreshConsultationSignal = false;
            result.HasExpandRecommendationSignal = false;
            result.HasNarrowRefinementSignal = true;
            result.HasDeterministicProductIntent = true;

            if (hasExclude)
            {
                result.FollowUpType = "exclude";
            }
            else if (hasSimpleBudgetFollowUp)
            {
                result.FollowUpType = "budget_refinement";
                result.HasExpandRecommendationSignal = true;
            }
            else
            {
                result.FollowUpType = "soft_preference";
            }

            if (ContainsAny(text, "may khoe", "khoe hon", "manh hon", "boc hon"))
            {
                result.ComparisonFeature = "power";
            }
            else if (ContainsAny(text, "cop rong", "de do", "chua do"))
            {
                result.ComparisonFeature = "storage";
                result.WantsLargeStorage = true;
            }
            else if (ContainsAny(text,
     "tiet kiem xang",
     "it hao xang",
     "it ton xang",
     "an xang it",
     "do hao xang",
     "tiet kiem hon"))
            {
                result.ComparisonFeature = "fuel_saving";
                result.WantsFuelSaving = true;
            }
            else if (ContainsAny(text, "em hon", "di em"))
            {
                result.ComparisonFeature = "ride_comfort";
            }
            else if (ContainsAny(text, "dep hon", "xe dep hon", "thoi trang hon", "sang hon"))
            {
                result.RequestedStyles.Add("elegant");
            }

            return true;
        }
        private static bool LooksLikeBrandInventoryQuestion(string text)
        {
            text = Normalize(text);

            return ContainsAny(text,
                "co cac hang nao",
                "co nhung hang nao",
                "shop co cac hang nao",
                "shop co nhung hang nao",
                "shop co hang nao",
                "shop co hang gi",
                "shop ban hang nao",
                "ben minh co hang nao",
                "ben minh co hang gi",
                "ben minh ban hang nao",
                "cua hang co hang nao",
                "cua hang co hang gi",
                "danh sach hang",
                "liet ke hang",
                "cac hang xe",
                "nhung hang xe",
                "hang xe nao");
        }
        private static bool LooksLikeOrdinalCompareIntent(string text)
        {
            text = Normalize(text);

            bool hasCompareSignal =
                text.Contains("so sanh") ||
                text.Contains("so voi") ||
                text.Contains("hon") ||
                text.Contains("khac nhau");

            bool hasOrdinalSignal =
                text.Contains("xe dau") ||
                text.Contains("mau dau") ||
                text.Contains("con dau") ||
                text.Contains("dau tien") ||
                text.Contains("xe cuoi") ||
                text.Contains("mau cuoi") ||
                text.Contains("con cuoi") ||
                text.Contains("cuoi cung") ||
                text.Contains("xe thu") ||
                text.Contains("mau thu") ||
                text.Contains("con thu") ||
                text.Contains("xe so") ||
                text.Contains("mau so") ||
                text.Contains("con so");

            return hasCompareSignal && hasOrdinalSignal;
        }
    }
}
