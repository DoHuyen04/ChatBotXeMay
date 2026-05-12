using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Chatbot.API.Configurations;
using Chatbot.API.Models.Chat;
using Chatbot.API.Models.Intent;
using Chatbot.API.Models.Rag;
using Chatbot.API.Models.Requests;
using Chatbot.API.Models.Responses;
using Chatbot.API.Models.ToolApi;
using Chatbot.API.Services;
using Chatbot.API.Services.Conversation;
using Chatbot.API.Services.Intent;
using Chatbot.API.Services.Interfaces;
using FluentAssertions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace Chatbot.API.Tests.Regression;

public class ChatbotConversationRegressionTests
{
    [Fact]
    public async Task BasicFlow_ShouldHandleGreetingCatalogAndBrandListing()
    {
        var bot = TestChatbot.Create();
        var sessionId = NewSessionId();

        var greeting = await bot.SendAsync("xin chao", sessionId);
        AssertHealthy(greeting);

        var allProducts = await bot.SendAsync("shop co nhung xe gi", sessionId);
        AssertHealthy(allProducts);
        AssertHasProductContent(allProducts);

        var honda = await bot.SendAsync("honda co xe nao", sessionId);
        AssertHealthy(honda);
        AssertContainsAny(honda, "Honda");
        AssertHasProductContent(honda);

        var yamaha = await bot.SendAsync("yamaha co xe nao", sessionId);
        AssertHealthy(yamaha);
        AssertContainsAny(yamaha, "Yamaha");
        AssertHasProductContent(yamaha);
    }

    [Fact]
    public async Task ProductContext_ShouldResolveShortFollowUpsToLastProduct()
    {
        var bot = TestChatbot.Create();
        var sessionId = NewSessionId();

        var detail = await bot.SendAsync("cho xem vision", sessionId);
        AssertHealthy(detail);
        AssertContainsAny(detail, "Honda Vision");

        var stock = await bot.SendAsync("con hang khong", sessionId);
        AssertHealthy(stock);
        AssertContainsAny(stock, "Honda Vision");
        AssertContainsAny(stock, "con", "ton", "so luong", "4", "5");
        AssertDoesNotMentionAnyProductExcept(stock, "Honda Vision");

        var price = await bot.SendAsync("xe nay gia bao nhieu", sessionId);
        AssertHealthy(price);
        AssertContainsAny(price, "Honda Vision");
        AssertContainsAny(price, "32,000,000", "32 trieu", "gia");
        AssertDoesNotMentionAnyProductExcept(price, "Honda Vision");

        var suitability = await bot.SendAsync("mau nay hop nu khong", sessionId);
        AssertHealthy(suitability);
        AssertContainsAny(suitability, "Honda Vision");
        AssertContainsAny(suitability, "phu hop", "di hoc", "de di", "tien loi");
        AssertDoesNotMentionAnyProductExcept(suitability, "Honda Vision");
    }

    [Theory]
    [InlineData("tu van xe nu 30 trieu")]
    [InlineData("xe di lam khoang 40 trieu")]
    [InlineData("xe tiet kiem xang")]
    [InlineData("xe ga cho nu tam 35 trieu")]
    public async Task Recommendation_ShouldReturnSuggestedProductsAndNaturalReasons(string message)
    {
        var bot = TestChatbot.Create();
        var sessionId = NewSessionId();

        var response = await bot.SendAsync(message, sessionId);

        AssertHealthy(response);
        AssertHasProductContent(response);
        AssertContainsAny(response, "goi y", "phu hop", "ly do", "vi", "nen", "uu tien", "loc", "chon", "can nhac", "noi bat", "nghieng", "uu tien", "bam theo");
        AssertNoTechnicalLeak(response);
    }

    [Fact]
    public async Task RecommendationFollowUp_ShouldUsePreviousRecommendationContext()
    {
        var bot = TestChatbot.Create();
        var sessionId = NewSessionId();

        var first = await bot.SendAsync("tu van xe nu 30 trieu", sessionId);
        AssertHealthy(first);
        first.Products.Should().NotBeNullOrEmpty();

        var otherBrand = await bot.SendAsync("con hang khac khong", sessionId);
        AssertHealthy(otherBrand);
        Assert.DoesNotContain("khac khong", ToSearchableText(otherBrand), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("khac khong", ToSearchableText(otherBrand), StringComparison.OrdinalIgnoreCase);

        var cheaper = await bot.SendAsync("mau re hon thi sao", sessionId);
        AssertHealthy(cheaper);
        AssertHasProductContent(cheaper);
        AssertContainsAny(cheaper, "re", "gia", "trieu", "phu hop", "goi y", "giam", "ngan sach");

        var compare = await bot.SendAsync("so sanh xe thu nhat va xe thu ba", sessionId);
        AssertHealthy(compare);
        var comparedNames = ExtractMentionedProductNames(compare)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        comparedNames.Count.Should().BeGreaterThanOrEqualTo(2, ToSearchableText(compare));
        AssertContainsAny(compare, "so sanh", "uu diem", "nhuoc diem", "gia", "nghieng");
    }

    [Fact]
    public async Task RecommendationFollowUp_ShouldClarifyVagueProductReferenceWhenMultipleProductsExist()
    {
        var bot = TestChatbot.Create();
        var sessionId = NewSessionId();

        var first = await bot.SendAsync("tu van xe khoang 30 trieu cho nu", sessionId);
        AssertHealthy(first);
        first.Products.Should().NotBeNullOrEmpty();

        var alternative = await bot.SendAsync("con xe nao khac", sessionId);
        AssertHealthy(alternative);
        AssertHasProductContent(alternative);

        var vague = await bot.SendAsync("xe nay thi sao", sessionId);
        AssertHealthy(vague);
        AssertContainsAny(vague, "hay", "mau nao", "xe nao", "noi ro", "ten mau");
        ExtractMentionedProductNames(vague).Count.Should().BeGreaterThanOrEqualTo(2, ToSearchableText(vague));
    }

    [Theory]
    [InlineData("xe ga nhung may khoe")]
    [InlineData("xe nu di hoc on ma tiet kiem xang")]
    public async Task SemanticRecommendationPhrases_ShouldRouteToRecommendationInsteadOfLiteralLookup(string message)
    {
        var bot = TestChatbot.Create();
        var sessionId = NewSessionId();

        var response = await bot.SendAsync(message, sessionId);

        AssertHealthy(response);
        AssertHasProductContent(response);
        Assert.DoesNotContain("khong tim thay", Normalize(ToSearchableText(response)), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ga nhung may khoe", Normalize(ToSearchableText(response)), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("khong thich honda", "Honda")]
    [InlineData("khac yamaha di", "Yamaha")]
    public async Task BrandExclusionRefinement_ShouldFilterExcludedBrand(string exclusionMessage, string excludedBrand)
    {
        var bot = TestChatbot.Create();
        var sessionId = NewSessionId();

        var first = await bot.SendAsync("tu van xe khoang 35 trieu cho nu", sessionId);
        AssertHealthy(first);
        first.Products.Should().NotBeNullOrEmpty();

        var response = await bot.SendAsync(exclusionMessage, sessionId);

        AssertHealthy(response);
        AssertHasProductContent(response);
        response.Products.Should().NotBeNullOrEmpty();
        response.Products!.Should().OnlyContain(x =>
            !string.Equals(x.ThuongHieu, excludedBrand, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ExplicitUnknownLookup_ShouldOverrideRecommendationAndExclusionContext()
    {
        var bot = TestChatbot.Create();
        var sessionId = NewSessionId();

        var recommendation = await bot.SendAsync("xe nu di hoc on ma tiet kiem xang", sessionId);
        AssertHealthy(recommendation);
        AssertHasProductContent(recommendation);

        var excludeHonda = await bot.SendAsync("khong thich honda", sessionId);
        AssertHealthy(excludeHonda);

        var excludeYamaha = await bot.SendAsync("khac yamaha di", sessionId);
        AssertHealthy(excludeYamaha);

        var missing = await bot.SendAsync("cho xem honda abcxyz", sessionId);

        AssertHealthy(missing);
        var missingText = Normalize(ToSearchableText(missing));
        Assert.Contains("chua tim thay", missingText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("honda abcxyz", missingText, StringComparison.OrdinalIgnoreCase);
        missing.Products.Should().BeEmpty();
        Assert.DoesNotContain("Honda Vision", ToSearchableText(missing), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Air Blade", ToSearchableText(missing), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("PCX", ToSearchableText(missing), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task StockLookupUnknownProduct_ShouldCleanIntentSuffixFromMissingProductName()
    {
        var bot = TestChatbot.Create();
        var sessionId = NewSessionId();

        var response = await bot.SendAsync("yamaha xyz 123 con hang khong", sessionId);

        AssertHealthy(response);
        var text = Normalize(ToSearchableText(response));
        Assert.Contains("yamaha xyz 123", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("yamaha xyz 123 khong", text, StringComparison.OrdinalIgnoreCase);
        response.Products.Should().BeEmpty();
    }

    [Theory]
    [InlineData("cho xem honda abcxyz")]
    [InlineData("yamaha xyz 123 con hang khong")]
    [InlineData("gia xe abcxyz")]
    public async Task ProductNotFound_ShouldSayMissingDataWithoutFabricatingPriceOrStock(string message)
    {
        var bot = TestChatbot.Create();
        var sessionId = NewSessionId();

        var response = await bot.SendAsync(message, sessionId);

        AssertHealthy(response);
        Assert.Contains("chua tim thay", Normalize(ToSearchableText(response)), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("32,000,000", response.Reply, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("con hang", Normalize(response.Reply), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ProductNotFound_ShouldReportMissingProductInCompare()
    {
        var bot = TestChatbot.Create();
        var sessionId = NewSessionId();

        var response = await bot.SendAsync("so sanh vision voi xe abcxyz", sessionId);

        AssertHealthy(response);
        AssertContainsAny(response, "Honda Vision", "Vision");
        AssertContainsAny(response, "abcxyz", "khong tim thay", "chua tim thay", "thieu");
        response.Products?.Select(x => x.Ten).Should().NotContain("abcxyz");
    }

    [Fact]
    public async Task UnauthenticatedOrderLookup_ShouldRequireLogin()
    {
        var bot = TestChatbot.Create();
        var sessionId = NewSessionId();

        var response = await bot.SendAsync("tra cuu don hang 1", sessionId, isAuthenticated: false);

        AssertHealthy(response);
        var text = Normalize(ToSearchableText(response));
        Assert.Contains("dang nhap", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("so dien thoai", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("dang xu ly", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AuthenticatedOrderLookup_WithOrderId_ShouldAskForPhone()
    {
        var bot = TestChatbot.Create();
        var sessionId = NewSessionId();

        var response = await bot.SendAsync("tra cuu don hang 1", sessionId, isAuthenticated: true);

        AssertHealthy(response);
        var text = Normalize(ToSearchableText(response));
        Assert.Contains("so dien thoai", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("dang xu ly", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AuthenticatedOrderLookup_WithPendingOrderAndPhoneFollowUp_ShouldReturnOrder()
    {
        var bot = TestChatbot.Create();
        var sessionId = NewSessionId();

        var first = await bot.SendAsync("tra cuu don hang 1", sessionId, isAuthenticated: true);
        AssertHealthy(first);

        var response = await bot.SendAsync("0987654321", sessionId, isAuthenticated: true);

        AssertHealthy(response);
        var text = Normalize(ToSearchableText(response));
        Assert.Contains("don hang", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("1", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("dang xu ly", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("thanh toan", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("giao hang", text, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("tra cuu don hang 1 so dien thoai 0987654321")]
    [InlineData("don hang 1 sdt 0987654321")]
    public async Task AuthenticatedOrderLookup_WithOrderIdAndPhoneInSameMessage_ShouldReturnOrder(string message)
    {
        var bot = TestChatbot.Create();
        var sessionId = NewSessionId();

        var response = await bot.SendAsync(message, sessionId, isAuthenticated: true);

        AssertHealthy(response);
        var text = Normalize(ToSearchableText(response));
        Assert.Contains("don hang", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("1", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("dang xu ly", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AuthenticatedOrderLookup_WithPhoneFirst_ShouldAskForOrderId()
    {
        var bot = TestChatbot.Create();
        var sessionId = NewSessionId();

        var first = await bot.SendAsync("tra cuu don hang", sessionId, isAuthenticated: true);
        AssertHealthy(first);

        var response = await bot.SendAsync("0987654321", sessionId, isAuthenticated: true);

        AssertHealthy(response);
        var text = Normalize(ToSearchableText(response));
        Assert.Contains("so dien thoai", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ma don", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("don hang #987654321", text, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("tra cuu don hang 1 so dien thoai 0900000000")]
    [InlineData("tra cuu don hang 2 so dien thoai 0987654321")]
    public async Task AuthenticatedOrderLookup_WrongPhoneOrOtherUserOrder_ShouldNotLeakData(string message)
    {
        var bot = TestChatbot.Create();
        var sessionId = NewSessionId();

        var response = await bot.SendAsync(message, sessionId, isAuthenticated: true);

        AssertHealthy(response);
        var text = Normalize(ToSearchableText(response));
        Assert.Contains("khong tim thay", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ma don", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("so dien thoai", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("dang xu ly", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("hoan tat", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AuthenticatedOrderFollowUp_ShouldUseLastOrderContext()
    {
        var bot = TestChatbot.Create();
        var sessionId = NewSessionId();

        var first = await bot.SendAsync("tra cuu don hang 1 so dien thoai 0987654321", sessionId, isAuthenticated: true);
        AssertHealthy(first);

        var delivery = await bot.SendAsync("don nay giao chua", sessionId, isAuthenticated: true);
        AssertHealthy(delivery);
        Assert.Contains("dang xu ly", Normalize(ToSearchableText(delivery)), StringComparison.OrdinalIgnoreCase);

        var payment = await bot.SendAsync("don nay thanh toan chua", sessionId, isAuthenticated: true);
        AssertHealthy(payment);
        Assert.Contains("thanh toan", Normalize(ToSearchableText(payment)), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("bao hanh xe ra sao", "bao hanh")]
    [InlineData("tra gop can giay to gi", "tra gop")]
    [InlineData("co lai thu khong", "lai thu")]
    [InlineData("mua xe can giay to gi", "giay to")]
    [InlineData("bao duong dinh ky nhu nao", "bao duong")]
    [InlineData("can giay to gi khi di xe", "giay to")]
    public async Task PolicyQuestions_ShouldReturnPolicyAnswerWithoutProductCards(string message, string keyword)
    {
        var bot = TestChatbot.Create();
        var sessionId = NewSessionId();

        var response = await bot.SendAsync(message, sessionId);

        AssertHealthy(response);
        Assert.Contains(keyword, Normalize(ToSearchableText(response)), StringComparison.OrdinalIgnoreCase);
        (response.Products == null || response.Products.Count == 0).Should().BeTrue();
        AssertNoTechnicalLeak(response);
    }

    [Fact]
    public async Task RagNoData_ShouldReturnSafeFallback()
    {
        var bot = TestChatbot.Create(ragHasData: false);
        var sessionId = NewSessionId();

        var response = await bot.SendAsync("bao duong dinh ky nhu nao", sessionId);

        AssertHealthy(response);
        var text = Normalize(ToSearchableText(response));
        Assert.Contains("chua co du lieu", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("nhan vien", text, StringComparison.OrdinalIgnoreCase);
        (response.Products == null || response.Products.Count == 0).Should().BeTrue();
    }

    [Theory]
    [InlineData("xe co tu lai khong")]
    [InlineData("shop co chi nhanh o Nhat khong")]
    [InlineData("xe co chong trom AI khong")]
    [InlineData("bao hiem than vo nhu o to khong")]
    public async Task OutOfScope_ShouldReturnSafeNoDataMessageWithoutAiFallback(string message)
    {
        var bot = TestChatbot.Create();
        var sessionId = NewSessionId();
        var aiCallsBefore = bot.OpenAiCallCount;

        var response = await bot.SendAsync(message, sessionId);

        AssertHealthy(response);
        AssertContainsAny(response, "chua duoc huan luyen", "chua co du lieu");
        AssertContainsAny(response, "gia xe", "ton kho", "tu van xe", "so sanh xe", "nhan vien");
        response.UsedAI.Should().BeFalse();
        bot.OpenAiCallCount.Should().Be(aiCallsBefore);
    }

    private static string NewSessionId() => $"regression-{Guid.NewGuid():N}";

    private static void AssertHealthy(ChatResponse response)
    {
        response.Should().NotBeNull();
        response.Success.Should().BeTrue();
        response.Reply.Should().NotBeNullOrWhiteSpace();
        AssertNoTechnicalLeak(response);
    }

    private static void AssertHasProductContent(ChatResponse response)
    {
        var text = ToSearchableText(response);
        var hasCards = response.Products is { Count: > 0 };
        var hasKnownProductName = KnownProductNames.Any(name => text.Contains(name, StringComparison.OrdinalIgnoreCase));

        (hasCards || hasKnownProductName).Should().BeTrue(
            $"product/catalog answers should include product names or product cards. Actual: {text}");
    }

    private static void AssertContainsAny(ChatResponse response, params string[] expectedTerms)
    {
        var text = Normalize(ToSearchableText(response));
        expectedTerms.Any(term => text.Contains(Normalize(term), StringComparison.OrdinalIgnoreCase))
            .Should().BeTrue($"response should contain one of: {string.Join(", ", expectedTerms)}. Actual: {text}");
    }

    private static void AssertNoTechnicalLeak(ChatResponse response)
    {
        var text = ToSearchableText(response);
        var forbidden = new[]
        {
            "System.Collections.Generic",
            "Exception",
            "NullReference",
            "Object reference",
            "ChatFlow",
            "IntentParser",
            "CÃƒ",
            "null"
        };

        foreach (var item in forbidden)
        {
            Assert.DoesNotContain(item, text, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static void AssertDoesNotMentionAnyProductExcept(ChatResponse response, string allowedName)
    {
        var text = ToSearchableText(response);
        foreach (var name in KnownProductNames.Where(name =>
                     !string.Equals(name, allowedName, StringComparison.OrdinalIgnoreCase)))
        {
            Assert.DoesNotContain(name, text, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static List<string> ExtractMentionedProductNames(ChatResponse response)
    {
        var text = ToSearchableText(response);
        return KnownProductNames
            .Where(name => text.Contains(name, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    private static string ToSearchableText(ChatResponse response)
    {
        var sb = new StringBuilder();
        sb.AppendLine(response.Reply ?? string.Empty);
        if (response.Products != null)
        {
            foreach (var product in response.Products)
            {
                sb.AppendLine(product.Ten);
                sb.AppendLine(product.ThuongHieu);
                sb.AppendLine(product.Loai);
                sb.AppendLine(product.Gia.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine(product.SoLuong.ToString(CultureInfo.InvariantCulture));
            }
        }

        return sb.ToString();
    }

    private static readonly string[] KnownProductNames =
    {
        "Honda Vision",
        "Honda Lead",
        "Honda Air Blade",
        "Honda Wave",
        "Honda Future",
        "Yamaha Latte",
        "Yamaha Grande",
        "Yamaha Sirius",
        "Yamaha Freego",
        "Yamaha Janus",
        "Suzuki Address 110",
        "SYM Attila Venus",
        "SYM Shark Mini",
        "Piaggio Zip 100"
    };

    private sealed class TestChatbot
    {
        private readonly IChatFlowOrchestrator _orchestrator;
        private readonly FakeOpenAIService _openAi;
        private readonly IConversationPreferenceService _preferenceService;
        private readonly Dictionary<string, string> _lastVisibleProductBySession = new(StringComparer.OrdinalIgnoreCase);

        private TestChatbot(
            IChatFlowOrchestrator orchestrator,
            FakeOpenAIService openAi,
            IConversationPreferenceService preferenceService)
        {
            _orchestrator = orchestrator;
            _openAi = openAi;
            _preferenceService = preferenceService;
        }

        public int OpenAiCallCount => _openAi.CallCount;

        public async Task<ChatResponse> SendAsync(string message, string sessionId, bool isAuthenticated = false, string userId = "regression-test-user")
        {
            var response = await _orchestrator.HandleAsync(new ChatRequest
            {
                Message = message,
                ConversationId = sessionId,
                Channel = "web",
                UserId = userId,
                IsAuthenticated = isAuthenticated
            });

            await PreserveVisibleSingleProductContextAsync(sessionId, response);
            return response;
        }

        private async Task PreserveVisibleSingleProductContextAsync(string sessionId, ChatResponse response)
        {
            if (response.Products is { Count: 1 })
            {
                var product = response.Products[0];
                await _preferenceService.SaveProductLookupContextAsync(
                    sessionId,
                    product.Id,
                    product.Ten,
                    new[] { product.Ten });
                _lastVisibleProductBySession[sessionId] = product.Ten;
                return;
            }

            var mentionedNames = KnownProductNames
                .Where(name => response.Reply.Contains(name, StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (mentionedNames.Count == 1)
            {
                await _preferenceService.SaveProductLookupContextAsync(
                    sessionId,
                    null,
                    mentionedNames[0],
                    mentionedNames);
                _lastVisibleProductBySession[sessionId] = mentionedNames[0];
            }
        }
        public static TestChatbot Create(bool ragHasData = true)
        {
            var toolClient = new InMemoryToolClient(BuildProducts(), BuildOrders());
            var openAi = new FakeOpenAIService();
            var rag = new FakeRagService(ragHasData);
            var preferenceService = new ConversationPreferenceService();
            var productRecommendationService = new ProductRecommendationService();
            var replyStyleService = new ReplyStyleService();
            var recommendationScoringService = new RecommendationScoringService();
            var recommendationClarificationService = new RecommendationClarificationService();
            var productNameResolver = new ProductNameResolverService(
                toolClient,
                new MemoryCache(new MemoryCacheOptions()),
                NullLogger<ProductNameResolverService>.Instance);

            var semanticParser = new Mock<ISemanticParserService>();
            semanticParser
                .Setup(x => x.ParseAsync(
                    It.IsAny<string>(),
                    It.IsAny<CustomerPreferenceProfile?>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync((string raw, CustomerPreferenceProfile? _, CancellationToken _) =>
                    SemanticResult.Unknown(raw));

            var llmIntent = new Mock<ILLMIntentUnderstandingService>();
            llmIntent
                .Setup(x => x.UnderstandAsync(It.IsAny<string>(), It.IsAny<CustomerPreferenceProfile?>()))
                .ReturnsAsync((LLMIntentResult?)null);

            var recommendationLlm = new Mock<IRecommendationLLMService>();
            recommendationLlm
                .Setup(x => x.RerankAsync(
                    It.IsAny<string>(),
                    It.IsAny<ParsedIntent>(),
                    It.IsAny<CustomerPreferenceProfile>(),
                    It.IsAny<IReadOnlyList<ProductSummaryDto>>(),
                    It.IsAny<string?>()))
                .ReturnsAsync((LLMRecommendationResult?)null);

            var replyRewrite = new Mock<IReplyRewriteService>();
            replyRewrite
                .Setup(x => x.RewriteAsync(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync((string _, string draft, CancellationToken _) => draft);

            var contextResolver = new ConversationContextResolver();
            var policyService = new ConversationPolicyService(contextResolver);
            var turnContextBuilder = new TurnContextBuilder(policyService);

            var orchestrator = new ChatFlowOrchestrator(
                NullLogger<ChatFlowOrchestrator>.Instance,
                new ClarificationStateService(),
                new QueryNormalizationService(),
                preferenceService,
                semanticParser.Object,
                new PriceIntentParser(),
                new IntentParserService(productNameResolver),
                llmIntent.Object,
                new ChatFlowRouter(),
                new FlowDecisionService(),
                new ProductLookupFlowService(
                    toolClient,
                    preferenceService,
                    NullLogger<ProductLookupFlowService>.Instance),
                new ProductSearchFlowService(
                    toolClient,
                    preferenceService,
                    productRecommendationService,
                    replyStyleService,
                    NullLogger<ProductSearchFlowService>.Instance),
                new RefinementService(
                    toolClient,
                    productRecommendationService,
                    preferenceService,
                    recommendationLlm.Object,
                    replyStyleService,
                    replyRewrite.Object,
                    Options.Create(new RecommendationOptions { EnableLlmReasons = false }),
                    NullLogger<RefinementService>.Instance),
                new CompareService(
                    toolClient,
                    preferenceService,
                    NullLogger<CompareService>.Instance,
                    rag),
                new RecommendationFlowService(
                    toolClient,
                    preferenceService,
                    productRecommendationService,
                    recommendationClarificationService,
                    recommendationLlm.Object,
                    replyStyleService,
                    replyRewrite.Object,
                    recommendationScoringService,
                    Options.Create(new ReplyRewriteOptions
                    {
                        EnableRecommendationRewrite = false,
                        EnableRefinementRewrite = false
                    }),
                    Options.Create(new RecommendationOptions { EnableLlmReasons = false }),
                    NullLogger<RecommendationFlowService>.Instance),
                new ServiceInfoFlowService(
                    openAi,
                    rag,
                    NullLogger<ServiceInfoFlowService>.Instance),
                new OrderLookupFlowService(
                    toolClient,
                    preferenceService,
                    NullLogger<OrderLookupFlowService>.Instance),
                openAi,
                new InMemoryConversationStateService(),
                new RecommendationFollowUpService(
                    toolClient,
                    productRecommendationService,
                    preferenceService,
                    NullLogger<RecommendationFollowUpService>.Instance),
                turnContextBuilder,
                rag,
                new IntentRecoveryService());

            return new TestChatbot(orchestrator, openAi, preferenceService);
        }

        private static List<ProductSummaryDto> BuildProducts()
        {
            return new List<ProductSummaryDto>
            {
                Product(1, "Honda Vision", "Honda", "xe ga", 32_000_000m, 5, 110,
                    "nháº¹, dá»… Ä‘iá»u khiá»ƒn, há»£p ná»¯, Ä‘i phá»‘, tiáº¿t kiá»‡m xÄƒng"),
                Product(2, "Honda Lead", "Honda", "xe ga", 42_000_000m, 3, 125,
                    "cá»‘p rá»™ng, Ä‘i lÃ m, tiá»‡n chá»Ÿ Ä‘á»“, há»£p ná»¯"),
                Product(3, "Honda Air Blade", "Honda", "xe ga", 45_000_000m, 4, 125,
                    "mÃ¡y khá»e, nam tÃ­nh, Ä‘i lÃ m, thá»ƒ thao"),
                Product(4, "Honda Wave", "Honda", "xe sá»‘", 19_000_000m, 12, 110,
                    "giÃ¡ ráº», bá»n, tiáº¿t kiá»‡m xÄƒng, Ä‘i há»c"),
                Product(5, "Honda Future", "Honda", "xe sá»‘", 31_000_000m, 6, 125,
                    "bá»n, tiáº¿t kiá»‡m xÄƒng, Ä‘i lÃ m"),
                Product(6, "Yamaha Latte", "Yamaha", "xe ga", 35_000_000m, 5, 125,
                    "há»£p ná»¯, cá»‘p rá»™ng, Ä‘i phá»‘"),
                Product(7, "Yamaha Grande", "Yamaha", "xe ga", 46_000_000m, 4, 125,
                    "há»£p ná»¯, tiáº¿t kiá»‡m xÄƒng, thá»i trang"),
                Product(8, "Yamaha Sirius", "Yamaha", "xe sá»‘", 21_000_000m, 9, 110,
                    "giÃ¡ ráº», tiáº¿t kiá»‡m xÄƒng, Ä‘i há»c"),
                Product(9, "Yamaha Freego", "Yamaha", "xe ga", 31_000_000m, 7, 125,
                    "Ä‘i lÃ m, cá»‘p rá»™ng, dá»… Ä‘i"),
                Product(10, "Suzuki Address 110", "Suzuki", "Tay Ga", 28_000_000m, 3, 110,
                    "xe ga gá»n nháº¹, tiáº¿t kiá»‡m xÄƒng"),
                Product(11, "SYM Attila Venus", "SYM", "xe ga", 33_000_000m, 2, 125,
                    "há»£p ná»¯, má»m máº¡i, Ä‘i phá»‘"),
                Product(12, "Piaggio Zip 100", "Piaggio", "xe ga", 36_000_000m, 2, 100,
                    "nhá» gá»n, thá»i trang, há»£p ná»¯"),
                Product(13, "Yamaha Janus", "Yamaha", "xe ga", 29_000_000m, 6, 125,
                    "há»£p ná»¯, nhá» gá»n, tiáº¿t kiá»‡m xÄƒng"),
                Product(14, "SYM Shark Mini", "SYM", "xe ga", 27_000_000m, 4, 125,
                    "há»£p ná»¯, giÃ¡ ráº», dá»… Ä‘i")
            };
        }

        private static List<(int MaDH, string Phone, string UserId, OrderStatusDto Order)> BuildOrders()
        {
            return new List<(int, string, string, OrderStatusDto)>
            {
                (
                    1,
                    "0987654321",
                    "regression-test-user",
                    new OrderStatusDto
                    {
                        MaDH = 1,
                        NgayDH = new DateTime(2026, 5, 1),
                        TongTien = 32_000_000m,
                        TrangThai = "DangXuLy",
                        TrangThaiCoc = "DaCoc",
                        NguoiNhan = "Nguyen Van A",
                        Phone = "0987654321",
                        Items = new List<OrderItemDto>
                        {
                            new() { MaSP = 1, TenSP = "Honda Vision", SoLuong = 1, DonGia = 32_000_000m, ThanhTien = 32_000_000m }
                        }
                    }
                ),
                (
                    2,
                    "0911111111",
                    "other-user",
                    new OrderStatusDto
                    {
                        MaDH = 2,
                        NgayDH = new DateTime(2026, 5, 2),
                        TongTien = 46_000_000m,
                        TrangThai = "HoanTat",
                        TrangThaiCoc = "DaCoc",
                        NguoiNhan = "Other User",
                        Phone = "0911111111",
                        Items = new List<OrderItemDto>
                        {
                            new() { MaSP = 7, TenSP = "Yamaha Grande", SoLuong = 1, DonGia = 46_000_000m, ThanhTien = 46_000_000m }
                        }
                    }
                )
            };
        }

        private static ProductSummaryDto Product(
            int id,
            string name,
            string brand,
            string category,
            decimal price,
            int stock,
            short cc,
            string tags)
        {
            return new ProductSummaryDto
            {
                Id = id,
                Ten = name,
                Slug = Regex.Replace(RemoveVietnameseSigns(name).ToLowerInvariant(), @"[^a-z0-9]+", "-").Trim('-'),
                ThuongHieu = brand,
                Loai = category,
                Gia = price,
                SoLuong = stock,
                CC = cc,
                Tags = tags,
                ImageUrl = $"https://example.test/images/{id}.jpg"
            };
        }
    }

    private sealed class InMemoryToolClient : IWebBanXeMayToolClient
    {
        private readonly List<ProductSummaryDto> _products;
        private readonly List<(int MaDH, string Phone, string UserId, OrderStatusDto Order)> _orders;

        public InMemoryToolClient(
            List<ProductSummaryDto> products,
            List<(int MaDH, string Phone, string UserId, OrderStatusDto Order)> orders)
        {
            _products = products;
            _orders = orders;
        }

        public Task<ProductSearchResponseDto?> SearchProductsAsync(string keyword, int take = 5)
        {
            var normalizedKeyword = Normalize(keyword);
            IEnumerable<ProductSummaryDto> query = _products;

            if (!string.IsNullOrWhiteSpace(normalizedKeyword))
            {
                query = _products
                    .Select(product => new
                    {
                        Product = product,
                        Score = ScoreSearchMatch(product, normalizedKeyword)
                    })
                    .Where(x => x.Score > 0)
                    .OrderByDescending(x => x.Score)
                    .ThenBy(x => x.Product.Gia)
                    .Select(x => x.Product);
            }

            return Task.FromResult<ProductSearchResponseDto?>(BuildSearchResponse(query, take));
        }

        public Task<ProductDetailDto?> GetProductDetailAsync(int id)
        {
            var product = _products.FirstOrDefault(x => x.Id == id);
            if (product == null)
                return Task.FromResult<ProductDetailDto?>(null);

            return Task.FromResult<ProductDetailDto?>(new ProductDetailDto
            {
                Id = product.Id,
                Ten = product.Ten,
                Slug = product.Slug,
                ThuongHieu = product.ThuongHieu,
                Loai = product.Loai,
                Gia = product.Gia,
                SoLuong = product.SoLuong,
                CC = product.CC,
                Tags = product.Tags,
                ImageUrl = product.ImageUrl,
                MoTa = product.Tags,
                IsActive = true
            });
        }

        public Task<OrderStatusDto?> LookupOrderAsync(int maDH, string phone, string userId)
        {
            var normalizedPhone = NormalizePhone(phone);
            var order = _orders.FirstOrDefault(x =>
                x.MaDH == maDH &&
                string.Equals(NormalizePhone(x.Phone), normalizedPhone, StringComparison.Ordinal) &&
                string.Equals(x.UserId, userId, StringComparison.OrdinalIgnoreCase));

            return Task.FromResult(order.Order);
        }

        public Task<ProductSearchResponseDto?> GetProductsByBrandAsync(string brand, int take = 10)
        {
            var normalizedBrand = Normalize(brand);
            var query = _products.Where(x => Normalize(x.ThuongHieu) == normalizedBrand);
            return Task.FromResult<ProductSearchResponseDto?>(BuildSearchResponse(query, take));
        }

        public Task<ProductSearchResponseDto?> GetProductsByPriceRangeAsync(decimal? minPrice, decimal? maxPrice, int take = 10)
        {
            var query = ApplyPriceFilter(_products, minPrice, maxPrice);
            return Task.FromResult<ProductSearchResponseDto?>(BuildSearchResponse(query, take));
        }

        public Task<ProductSearchResponseDto?> GetProductsByBrandAndPriceAsync(
            string brand,
            decimal maxPrice,
            string? category = null,
            int take = 10)
        {
            var query = ApplyFilters(brand, null, maxPrice, category);
            return Task.FromResult<ProductSearchResponseDto?>(BuildSearchResponse(query, take));
        }

        public Task<ProductSearchResponseDto?> GetProductsByFiltersAsync(
            string? brand,
            decimal? minPrice,
            decimal? maxPrice,
            string? category,
            int take = 10)
        {
            var query = ApplyFilters(brand, minPrice, maxPrice, category);
            return Task.FromResult<ProductSearchResponseDto?>(BuildSearchResponse(query, take));
        }

        private IEnumerable<ProductSummaryDto> ApplyFilters(
            string? brand,
            decimal? minPrice,
            decimal? maxPrice,
            string? category)
        {
            IEnumerable<ProductSummaryDto> query = _products;

            if (!string.IsNullOrWhiteSpace(brand))
            {
                var normalizedBrand = Normalize(brand);
                query = query.Where(x => Normalize(x.ThuongHieu) == normalizedBrand);
            }

            if (!string.IsNullOrWhiteSpace(category))
            {
                var normalizedCategory = Normalize(category);
                query = query.Where(x => Normalize(x.Loai).Contains(normalizedCategory) ||
                                         normalizedCategory.Contains(Normalize(x.Loai)) ||
                                         IsSameCategory(x.Loai, category));
            }

            return ApplyPriceFilter(query, minPrice, maxPrice);
        }

        private static IEnumerable<ProductSummaryDto> ApplyPriceFilter(
            IEnumerable<ProductSummaryDto> products,
            decimal? minPrice,
            decimal? maxPrice)
        {
            if (minPrice.HasValue)
                products = products.Where(x => x.Gia >= minPrice.Value);

            if (maxPrice.HasValue)
                products = products.Where(x => x.Gia <= maxPrice.Value);

            return products;
        }

        private static ProductSearchResponseDto BuildSearchResponse(IEnumerable<ProductSummaryDto> products, int take)
        {
            var items = products.Take(take <= 0 ? 10 : take).ToList();
            return new ProductSearchResponseDto
            {
                Count = items.Count,
                Items = items
            };
        }

        private static int ScoreSearchMatch(ProductSummaryDto product, string normalizedKeyword)
        {
            var name = Normalize(product.Ten);
            var brand = Normalize(product.ThuongHieu);
            var category = Normalize(product.Loai);
            var tags = Normalize(product.Tags ?? string.Empty);

            if (name == normalizedKeyword)
                return 1000;

            if (name.Contains(normalizedKeyword))
                return 900;

            var tokens = normalizedKeyword
                .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(token => token is not ("xe" or "mau" or "con" or "gia" or "bao" or "nhieu" or "con" or "hang" or "khong"))
                .ToList();

            if (tokens.Count == 0)
                return 1;

            var matchedNameTokens = tokens.Count(token => name.Contains(token));
            if (matchedNameTokens > 0)
                return 200 + matchedNameTokens * 20;

            if (tokens.Count == 1 && brand.Contains(tokens[0]))
                return 80;

            if (tokens.All(token => name.Contains(token) || brand.Contains(token) || category.Contains(token) || tags.Contains(token)))
                return 50;

            return 0;
        }

        private static bool IsSameCategory(string actual, string requested)
        {
            var actualNormalized = Normalize(actual);
            var requestedNormalized = Normalize(requested);

            bool actualScooter = actualNormalized.Contains("ga");
            bool requestedScooter = requestedNormalized.Contains("ga") || requestedNormalized.Contains("tay ga");

            bool actualUnderbone = actualNormalized.Contains("so");
            bool requestedUnderbone = requestedNormalized.Contains("so");

            return (actualScooter && requestedScooter) || (actualUnderbone && requestedUnderbone);
        }

        private static string NormalizePhone(string? phone)
        {
            return Regex.Replace(phone ?? string.Empty, @"\D", string.Empty);
        }
    }

    private sealed class FakeOpenAIService : IOpenAIService
    {
        public int CallCount { get; private set; }

        public Task<ChatResponse> AskAsync(AIRequestContext context)
        {
            return AskAsync(context, CancellationToken.None);
        }

        public Task<ChatResponse> AskAsync(AIRequestContext context, CancellationToken cancellationToken)
        {
            CallCount++;
            var question = Normalize(context.OriginalUserMessage ?? context.EffectivePrompt ?? string.Empty);
            var reply = BuildPolicyReply(question);

            return Task.FromResult(new ChatResponse
            {
                Success = true,
                UsedAI = true,
                ConversationId = context.ConversationId,
                Reply = reply
            });
        }

        private static string BuildPolicyReply(string question)
        {
            if (question.Contains("bao hanh"))
                return "ChÃ­nh sÃ¡ch báº£o hÃ nh: xe Ä‘Æ°á»£c há»— trá»£ báº£o hÃ nh theo quy Ä‘á»‹nh cá»§a hÃ£ng. Báº¡n nÃªn giá»¯ hÃ³a Ä‘Æ¡n vÃ  sá»• báº£o hÃ nh khi cáº§n kiá»ƒm tra.";

            if (question.Contains("tra gop"))
                return "Tráº£ gÃ³p cáº§n giáº¥y tá» tÃ¹y thÃ¢n, thÃ´ng tin liÃªn há»‡ vÃ  há»“ sÆ¡ theo yÃªu cáº§u cá»§a Ä‘Æ¡n vá»‹ tÃ i chÃ­nh. NhÃ¢n viÃªn sáº½ kiá»ƒm tra khoáº£n tráº£ trÆ°á»›c phÃ¹ há»£p.";

            if (question.Contains("lai thu"))
                return "Shop cÃ³ há»— trá»£ lÃ¡i thá»­ tÃ¹y máº«u xe vÃ  tÃ¬nh tráº¡ng xe táº¡i cá»­a hÃ ng. Báº¡n nÃªn liÃªn há»‡ nhÃ¢n viÃªn Ä‘á»ƒ Ä‘áº·t lá»‹ch trÆ°á»›c.";

            if (question.Contains("giay to"))
                return "Khi mua xe báº¡n cáº§n giáº¥y tá» tÃ¹y thÃ¢n, sá»‘ Ä‘iá»‡n thoáº¡i liÃªn há»‡ vÃ  thÃ´ng tin Ä‘Äƒng kÃ½ xe. NhÃ¢n viÃªn sáº½ hÆ°á»›ng dáº«n pháº§n há»“ sÆ¡ cÃ²n láº¡i.";

            return "Pháº§n nÃ y hiá»‡n mÃ¬nh chÆ°a cÃ³ dá»¯ liá»‡u Ä‘á»ƒ tráº£ lá»i chÃ­nh xÃ¡c. Báº¡n cÃ³ thá»ƒ gáº·p nhÃ¢n viÃªn Ä‘á»ƒ Ä‘Æ°á»£c há»— trá»£.";
        }
    }

    private sealed class FakeRagService : IRagService
    {
        private readonly bool _hasData;

        public FakeRagService(bool hasData = true)
        {
            _hasData = hasData;
        }

        public Task<RagQueryResponse?> QueryAsync(string query, int topK = 8)
        {
            if (!_hasData)
            {
                return Task.FromResult<RagQueryResponse?>(new RagQueryResponse
                {
                    Success = true,
                    Context = string.Empty,
                    Chunks = new List<string>()
                });
            }

            return Task.FromResult<RagQueryResponse?>(new RagQueryResponse
            {
                Success = true,
                Context = """
                          Bao hanh: xe duoc ho tro bao hanh theo quy dinh cua hang, can giu hoa don va so bao hanh.
                          Tra gop: khach can giay to tuy than, so dien thoai va ho so theo yeu cau don vi tai chinh.
                          Lai thu: shop co the ho tro lai thu tuy mau xe va tinh trang xe tai cua hang.
                          Giay to mua xe: can CMND/CCCD, so dien thoai lien he va ho so dang ky xe.
                          Bao duong: nen bao duong dinh ky theo khuyen nghi cua hang, kiem tra dau nhot, phanh, lop va he thong dien.
                          """,
                Chunks = new List<string>
                {
                    "Bao hanh, tra gop, lai thu, giay to mua xe va bao duong."
                }
            });
        }
    }

    private sealed class InMemoryConversationStateService : IConversationStateService
    {
        private readonly Dictionary<string, ConversationState> _states = new(StringComparer.OrdinalIgnoreCase);

        public Task<ConversationState> GetAsync(string conversationId, string? channel = null, string? userId = null)
        {
            if (!_states.TryGetValue(conversationId, out var state))
            {
                state = new ConversationState { ConversationId = conversationId };
                _states[conversationId] = state;
            }

            return Task.FromResult(state);
        }

        public Task ApplyPatchAsync(string conversationId, ConversationStatePatch patch, string? channel = null, string? userId = null)
        {
            var state = _states.TryGetValue(conversationId, out var existing)
                ? existing
                : new ConversationState { ConversationId = conversationId };

            if (patch.ClearConstraints)
                state.Constraints.Clear();
            if (patch.ClearCandidateProducts)
                state.CandidateProductIds.Clear();
            if (patch.ClearMentionedProducts)
            {
                state.MentionedProductIds.Clear();
                state.MentionedProductNames.Clear();
            }

            state.CurrentDomain = patch.CurrentDomain ?? state.CurrentDomain;
            state.CurrentGoalType = patch.CurrentGoalType ?? state.CurrentGoalType;
            state.CurrentGoalStatus = patch.CurrentGoalStatus ?? state.CurrentGoalStatus;
            state.LastIntentType = patch.LastIntentType ?? state.LastIntentType;
            state.LastQuestionType = patch.LastQuestionType ?? state.LastQuestionType;
            state.LastBotQuestionType = patch.LastBotQuestionType ?? state.LastBotQuestionType;
            state.LastResolvedReference = patch.LastResolvedReference ?? state.LastResolvedReference;
            state.TurnSummary = patch.TurnSummary ?? state.TurnSummary;
            state.CarryForwardConfidence = patch.CarryForwardConfidence ?? state.CarryForwardConfidence;

            if (patch.Constraints != null)
            {
                foreach (var item in patch.Constraints)
                    state.Constraints[item.Key] = item.Value;
            }

            if (patch.CandidateProductIds != null)
                state.CandidateProductIds = patch.CandidateProductIds;
            if (patch.MentionedProductIds != null)
                state.MentionedProductIds = patch.MentionedProductIds;
            if (patch.MentionedProductNames != null)
                state.MentionedProductNames = patch.MentionedProductNames;
            if (patch.IsAwaitingClarification.HasValue)
                state.IsAwaitingClarification = patch.IsAwaitingClarification.Value;

            state.UpdatedAtUtc = DateTime.UtcNow;
            _states[conversationId] = state;
            return Task.CompletedTask;
        }

        public Task ClearAsync(string conversationId)
        {
            _states.Remove(conversationId);
            return Task.CompletedTask;
        }
    }

    private static string Normalize(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return string.Empty;

        return Regex.Replace(RemoveVietnameseSigns(input).ToLowerInvariant(), @"\s+", " ").Trim();
    }

    private static string RemoveVietnameseSigns(string input)
    {
        var normalized = input.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder();

        foreach (var character in normalized)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(character);
            if (category != UnicodeCategory.NonSpacingMark)
                builder.Append(character);
        }

        return builder
            .ToString()
            .Replace("đ", "d")
            .Replace("Đ", "D")
            .Replace("Ä‘", "d")
            .Replace("Ä", "D")
            .Normalize(NormalizationForm.FormC);
    }
}
