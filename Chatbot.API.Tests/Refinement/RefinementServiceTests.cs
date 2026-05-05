using Chatbot.API.Models.Intent;
using Chatbot.API.Models.ToolApi;
using Chatbot.API.Services;
using Chatbot.API.Services.Interfaces;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Microsoft.Extensions.Options;
using Chatbot.API.Configurations;
namespace Chatbot.API.Tests.Refinement;

public class RefinementServiceTests
{
    [Fact]
    public async Task HandleAsync_ShouldKeepPreviousBrand_WhenUserAddsCategoryCriterion()
    {
        var hondaWave = Product(1, "Honda Wave", "Honda", "xe số", 19_000_000m);
        var hondaFuture = Product(2, "Honda Future", "Honda", "xe số", 31_000_000m);
        var hondaVision = Product(3, "Honda Vision", "Honda", "xe ga", 31_000_000m);
        var suzukiSmash = Product(4, "Suzuki Smash 110", "Suzuki", "xe số", 18_000_000m);

        string? requestedBrand = null;
        string? requestedCategory = null;

        var toolClient = new Mock<IWebBanXeMayToolClient>();
        toolClient
            .Setup(x => x.SearchProductsAsync(It.IsAny<string>(), It.IsAny<int>()))
            .ReturnsAsync((string keyword, int _) =>
            {
                var all = new[] { hondaWave, hondaFuture, hondaVision };
                var matched = all.FirstOrDefault(x => string.Equals(x.Ten, keyword, StringComparison.OrdinalIgnoreCase));

                return new ProductSearchResponseDto
                {
                    Count = matched == null ? 0 : 1,
                    Items = matched == null ? new List<ProductSummaryDto>() : new List<ProductSummaryDto> { matched }
                };
            });

        toolClient
            .Setup(x => x.GetProductsByFiltersAsync(
                It.IsAny<string?>(),
                It.IsAny<decimal?>(),
                It.IsAny<decimal?>(),
                It.IsAny<string?>(),
                It.IsAny<int>()))
            .Callback((string? brand, decimal? _, decimal? _, string? category, int _) =>
            {
                requestedBrand = brand;
                requestedCategory = category;
            })
            .ReturnsAsync(new ProductSearchResponseDto
            {
                Count = 3,
                Items = new List<ProductSummaryDto> { hondaWave, hondaFuture, suzukiSmash }
            });

        var ranking = new Mock<IProductRecommendationService>();
        ranking
            .Setup(x => x.RankProducts(
                It.IsAny<IEnumerable<ProductSummaryDto>>(),
                It.IsAny<ParsedIntent>(),
                It.IsAny<CustomerPreferenceProfile>(),
                It.IsAny<string>(),
                It.IsAny<int>()))
            .Returns((IEnumerable<ProductSummaryDto> products, ParsedIntent _, CustomerPreferenceProfile _, string _, int take) =>
                products.Take(take).ToList());

        var preferences = new Mock<IConversationPreferenceService>();
        preferences
            .Setup(x => x.UpdateCurrentRecommendedProductsAsync(
                It.IsAny<string>(),
                It.IsAny<IEnumerable<ProductSummaryDto>>(),
                It.IsAny<string>()))
            .Returns(Task.CompletedTask);

        var rewrite = new Mock<IReplyRewriteService>();
        rewrite
            .Setup(x => x.RewriteAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, string draft, CancellationToken _) => draft);

        var service = new RefinementService(
    toolClient.Object,
    ranking.Object,
    preferences.Object,
    Mock.Of<IRecommendationLLMService>(),
    new ReplyStyleService(),
    rewrite.Object,
    Options.Create(new RecommendationOptions()), // 👈 thêm dòng này
    Mock.Of<ILogger<RefinementService>>()
);
        var profile = new CustomerPreferenceProfile
        {
            PreferredBrand = "Honda",
            PreferredCategory = "côn tay",
            HasActiveRecommendationContext = true,
            CurrentRecommendedProducts = new List<string> { "Honda Wave", "Honda Vision", "Honda Future" },
            LastRecommendedProducts = new List<string> { "Honda Wave", "Honda Vision", "Honda Future" },
            BaseRecommendedProducts = new List<string> { "Honda Wave", "Honda Vision", "Honda Future" },
            ExcludedCategories = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "côn tay" }
        };

        var response = await service.HandleAsync(
            "conv-honda-category",
            "muốn mua xe số",
            new ParsedIntent
            {
                IntentType = "refine",
                IsFollowUp = true,
                Category = "xe số",
                HasNarrowRefinementSignal = true,
                ExcludedCategories = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "côn tay" }
            },
            profile);

        response.Should().NotBeNull();
        requestedBrand.Should().Be("Honda");
        requestedCategory.Should().Be("xe số");
        response!.Products.Should().OnlyContain(x => string.Equals(x.ThuongHieu, "Honda", StringComparison.OrdinalIgnoreCase));
        response.Products.Should().NotContain(x => x.Ten.Contains("Suzuki", StringComparison.OrdinalIgnoreCase));
        response.Reply.Should().NotContain("côn tay");
    }

    private static ProductSummaryDto Product(int id, string name, string brand, string category, decimal price)
    {
        return new ProductSummaryDto
        {
            Id = id,
            Ten = name,
            ThuongHieu = brand,
            Loai = category,
            Gia = price,
            SoLuong = 5,
            CC = 110
        };
    }
}
