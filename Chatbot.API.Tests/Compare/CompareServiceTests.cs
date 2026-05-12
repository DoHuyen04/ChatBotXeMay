using Chatbot.API.Models.Intent;
using Chatbot.API.Models.Rag;
using Chatbot.API.Models.ToolApi;
using Chatbot.API.Services;
using Chatbot.API.Services.Interfaces;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;

namespace Chatbot.API.Tests.Compare;

public class CompareServiceTests
{
    [Fact]
    public async Task CompareAsync_ShouldCloseWithFeatureBasedChoice_WhenComparingTwoProducts()
    {
        var products = BuildProducts();
        var service = BuildService(products);
        var intent = new ParsedIntent
        {
            IsDirectCompare = true,
            ComparisonFeature = "storage",
            MentionedProducts = new List<string> { "Honda Vision", "Honda Lead" }
        };

        var response = await service.CompareAsync(
            "conv-compare-2",
            "so sanh vision va lead theo tieu chi cop rong",
            intent,
            new CustomerPreferenceProfile());

        response.Should().NotBeNull();
        response!.Reply.Should().Contain("Honda Vision");
        response.Reply.Should().Contain("Honda Lead");
        response.Reply.Should().Contain("32,000,000");
        response.Reply.Should().Contain("cốp");
        response.Reply.Should().Contain("nghiêng");
        response.Products.Should().NotBeNull();
        response.Products!.Select(x => x.Ten).Should().Equal("Honda Vision", "Honda Lead");
        response.Products!.Select(x => x.Gia).Should().Equal(32_000_000m, 42_000_000m);
    }

    [Fact]
    public async Task CompareAsync_ShouldCloseWithFeatureBasedChoice_WhenComparingMoreThanTwoProducts()
    {
        var products = BuildProducts();
        var service = BuildService(products);
        var intent = new ParsedIntent
        {
            IsDirectCompare = true,
            ComparisonFeature = "low_seat",
            MentionedProducts = new List<string> { "Honda Vision", "Honda Lead", "Honda Air Blade" }
        };

        var response = await service.CompareAsync(
            "conv-compare-3",
            "so sanh vision lead air blade theo tieu chi de chong chan",
            intent,
            new CustomerPreferenceProfile());

        response.Should().NotBeNull();
        response!.Reply.Should().Contain("Honda Vision");
        response.Reply.Should().Contain("Honda Lead");
        response.Reply.Should().Contain("Honda Air Blade");
        response.Reply.Should().Contain("dễ chống chân");
        response.Reply.Should().Contain("nghiêng");
        response.Products.Should().NotBeNull();
        response.Products!.Select(x => x.Ten).Should().Equal("Honda Vision", "Honda Lead", "Honda Air Blade");
    }

    [Fact]
    public async Task CompareAsync_ShouldNotCloseWithChoice_WhenUserOnlyAsksPlainCompare()
    {
        var products = BuildProducts();
        var service = BuildService(products);
        var intent = new ParsedIntent
        {
            IsDirectCompare = true,
            MentionedProducts = new List<string> { "Honda Vision", "Honda Lead" }
        };

        var response = await service.CompareAsync(
            "conv-plain-compare",
            "so sanh vision va lead",
            intent,
            new CustomerPreferenceProfile());

        response.Should().NotBeNull();
        response!.Reply.Should().Contain("Honda Vision");
        response.Reply.Should().Contain("Honda Lead");
        response.Reply.Should().Contain("32,000,000");
        response.Reply.Should().Contain("ưu điểm");
        response.Reply.Should().Contain("nhược điểm");
        response.Products.Should().NotBeNull();
        response.Products!.Select(x => x.Ten).Should().Equal("Honda Vision", "Honda Lead");
        response.Products!.Select(x => x.Gia).Should().Equal(32_000_000m, 42_000_000m);
    }

    [Fact]
    public async Task CompareAsync_ShouldResolveOrdinalRecommendationReference_WithNamedProduct()
    {
        var products = BuildProducts();
        var service = BuildService(products);
        var intent = new ParsedIntent
        {
            IntentType = "compare",
            RouteFlow = ChatFlowType.Compare,
            IsDirectCompare = true,
            MentionedProducts = new List<string> { "Honda Wave" }
        };

        var profile = new CustomerPreferenceProfile
        {
            HasActiveRecommendationContext = true,
            CurrentRecommendedProducts = new List<string>
            {
                "Honda PCX",
                "Honda SH 150i",
                "Honda CBR 150R"
            },
            LastRecommendedProducts = new List<string>
            {
                "Honda PCX",
                "Honda SH 150i",
                "Honda CBR 150R"
            }
        };

        var response = await service.CompareAsync(
            "conv-compare-ordinal",
            "so sanh xe thu 2 va honda wave",
            intent,
            profile);

        response.Should().NotBeNull();
        response!.Products.Should().NotBeNull();
        response.Products!.Select(x => x.Ten).Should().Equal("Honda SH 150i", "Honda Wave");
        response.Reply.Should().Contain("Honda SH 150i");
        response.Reply.Should().Contain("Honda Wave");
    }

    [Fact]
    public async Task CompareAsync_ShouldResolveFirstAndLastRecommendationReferences()
    {
        var products = BuildProducts();
        var service = BuildService(products);
        var intent = new ParsedIntent
        {
            IntentType = "compare",
            RouteFlow = ChatFlowType.Compare,
            IsDirectCompare = true
        };

        var profile = new CustomerPreferenceProfile
        {
            HasActiveRecommendationContext = true,
            CurrentRecommendedProducts = new List<string>
            {
                "Honda PCX",
                "Honda SH 150i",
                "Honda Cub 125"
            },
            LastRecommendedProducts = new List<string>
            {
                "Honda PCX",
                "Honda SH 150i",
                "Honda Cub 125"
            }
        };

        var response = await service.CompareAsync(
            "conv-compare-first-last",
            "so sanh xe dau tien va xe cuoi",
            intent,
            profile);

        response.Should().NotBeNull();
        response!.Products.Should().NotBeNull();
        response.Products!.Select(x => x.Ten).Should().Equal("Honda PCX", "Honda Cub 125");
        response.Products!.Should().NotContain(x => x.Ten == "Yamaha Sirius");
    }

    [Fact]
    public async Task CompareAsync_ShouldKeepLastComparedProducts_WhenChoosingByFuelSaving()
    {
        var products = BuildProducts();
        var service = BuildService(products);
        var intent = new ParsedIntent
        {
            IntentType = "compare",
            RouteFlow = ChatFlowType.Compare,
            ComparisonFeature = "fuel_saving",
            WantsFuelSaving = true,
            MentionedProducts = new List<string> { "Honda PCX", "Honda Cub 125" }
        };

        var profile = new CustomerPreferenceProfile
        {
            HasActiveCompareContext = true,
            LastComparedProducts = new List<string> { "Honda PCX", "Honda Cub 125" }
        };

        var response = await service.CompareAsync(
            "conv-compare-fuel-followup",
            "tiet kiem xang chon xe nao",
            intent,
            profile);

        response.Should().NotBeNull();
        response!.Products.Should().NotBeNull();
        response.Products!.Select(x => x.Ten).Should().Equal("Honda PCX", "Honda Cub 125");
        response.Reply.Should().Contain("Honda PCX");
        response.Reply.Should().Contain("Honda Cub 125");
        response.Reply.Should().Contain("tiết kiệm xăng");
        response.Reply.Should().Contain("nghiêng");
    }

    private static CompareService BuildService(List<ProductSummaryDto> products)
    {
        var toolClient = new Mock<IWebBanXeMayToolClient>();
        toolClient
            .Setup(x => x.SearchProductsAsync(It.IsAny<string>(), It.IsAny<int>()))
            .ReturnsAsync((string keyword, int _) => new ProductSearchResponseDto
            {
                Count = products.Count,
                Items = products
            });

        var ragService = new Mock<IRagService>();
        ragService
            .Setup(x => x.QueryAsync(It.IsAny<string>(), It.IsAny<int>()))
            .ReturnsAsync(new RagQueryResponse { Success = false });

        var preferenceService = new Mock<IConversationPreferenceService>();
        preferenceService
            .Setup(x => x.SetComparedProductsAsync(It.IsAny<string>(), It.IsAny<IEnumerable<string>>()))
            .Returns(Task.CompletedTask);
        preferenceService
            .Setup(x => x.GetAsync(It.IsAny<string>()))
            .ReturnsAsync(new CustomerPreferenceProfile());

        var logger = new Mock<ILogger<CompareService>>();

        return new CompareService(
            toolClient.Object,
            preferenceService.Object,
            logger.Object,
            ragService.Object);
    }

    private static List<ProductSummaryDto> BuildProducts()
    {
        return new List<ProductSummaryDto>
        {
            new()
            {
                Id = 1,
                Ten = "Honda Vision",
                ThuongHieu = "Honda",
                Loai = "xe ga",
                Gia = 32_000_000m,
                SoLuong = 5,
                CC = 110
            },
            new()
            {
                Id = 2,
                Ten = "Honda Lead",
                ThuongHieu = "Honda",
                Loai = "xe ga",
                Gia = 42_000_000m,
                SoLuong = 3,
                CC = 125
            },
            new()
            {
                Id = 3,
                Ten = "Honda Air Blade",
                ThuongHieu = "Honda",
                Loai = "xe ga",
                Gia = 45_000_000m,
                SoLuong = 4,
                CC = 125
            },
            new()
            {
                Id = 4,
                Ten = "Honda PCX",
                ThuongHieu = "Honda",
                Loai = "xe ga",
                Gia = 56_000_000m,
                SoLuong = 7,
                CC = 150
            },
            new()
            {
                Id = 5,
                Ten = "Honda SH 150i",
                ThuongHieu = "Honda",
                Loai = "xe ga",
                Gia = 95_000_000m,
                SoLuong = 5,
                CC = 150
            },
            new()
            {
                Id = 6,
                Ten = "Honda CBR 150R",
                ThuongHieu = "Honda",
                Loai = "côn tay",
                Gia = 72_000_000m,
                SoLuong = 3,
                CC = 150
            },
            new()
            {
                Id = 7,
                Ten = "Honda Wave",
                ThuongHieu = "Honda",
                Loai = "xe số",
                Gia = 19_000_000m,
                SoLuong = 12,
                CC = 110
            },
            new()
            {
                Id = 8,
                Ten = "Honda Cub 125",
                ThuongHieu = "Honda",
                Loai = "xe số",
                Gia = 85_000_000m,
                SoLuong = 0,
                CC = 125
            },
            new()
            {
                Id = 9,
                Ten = "Yamaha Sirius",
                ThuongHieu = "Yamaha",
                Loai = "xe số",
                Gia = 21_000_000m,
                SoLuong = 9,
                CC = 110
            }
        };
    }
}
