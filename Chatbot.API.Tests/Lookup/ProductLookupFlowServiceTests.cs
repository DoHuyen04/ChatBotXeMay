using Chatbot.API.Models.Intent;
using Chatbot.API.Models.ToolApi;
using Chatbot.API.Services;
using Chatbot.API.Services.Interfaces;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;

namespace Chatbot.API.Tests.Lookup;

public class ProductLookupFlowServiceTests
{
    [Fact]
    public async Task HandleAsync_ShouldResolveReferenceFromLastRecommendedProducts()
    {
        var product = new ProductSummaryDto
        {
            Id = 10,
            Ten = "Honda Vision",
            ThuongHieu = "Honda",
            Loai = "xe ga",
            Gia = 32_000_000m,
            SoLuong = 4,
            CC = 110
        };

        var toolClient = new Mock<IWebBanXeMayToolClient>();
        toolClient
            .Setup(x => x.SearchProductsAsync(It.IsAny<string>(), It.IsAny<int>()))
            .ReturnsAsync(new ProductSearchResponseDto
            {
                Count = 1,
                Items = new List<ProductSummaryDto> { product }
            });
        toolClient
            .Setup(x => x.GetProductDetailAsync(product.Id))
            .ReturnsAsync((ProductDetailDto?)null);

        var preferences = new Mock<IConversationPreferenceService>();
        preferences
            .Setup(x => x.SaveProductLookupContextAsync(
                It.IsAny<string>(),
                product.Id,
                product.Ten,
                It.IsAny<IEnumerable<string>>()))
            .Returns(Task.CompletedTask);

        var service = new ProductLookupFlowService(
            toolClient.Object,
            preferences.Object,
            Mock.Of<ILogger<ProductLookupFlowService>>());

        var response = await service.HandleAsync(
            "conv-ref-lookup",
            "thong tin xe nay",
            new ParsedIntent { LookupField = "detail" },
            new CustomerPreferenceProfile
            {
                HasActiveRecommendationContext = true,
                LastRecommendedProducts = new List<string> { "Honda Vision", "Yamaha Latte" }
            });

        response.Should().NotBeNull();
        response!.Reply.Should().Contain("Honda Vision");
        response.Reply.Should().Contain("Honda");
        response.Reply.Should().Contain("32,000,000");
        response.Reply.Should().Contain("xe ga");
        response.Products.Should().ContainSingle(x => x.Ten == "Honda Vision");
    }

    [Fact]
    public async Task HandleAsync_ShouldAnswerCriterionFollowUpFromLastLookupProduct()
    {
        var product = new ProductSummaryDto
        {
            Id = 10,
            Ten = "Honda Vision",
            ThuongHieu = "Honda",
            Loai = "xe ga",
            Gia = 32_000_000m,
            SoLuong = 4,
            CC = 110
        };

        var toolClient = new Mock<IWebBanXeMayToolClient>();
        toolClient
            .Setup(x => x.SearchProductsAsync(It.IsAny<string>(), It.IsAny<int>()))
            .ReturnsAsync(new ProductSearchResponseDto
            {
                Count = 1,
                Items = new List<ProductSummaryDto> { product }
            });

        var preferences = new Mock<IConversationPreferenceService>();
        preferences
            .Setup(x => x.SaveProductLookupContextAsync(
                It.IsAny<string>(),
                product.Id,
                product.Ten,
                It.IsAny<IEnumerable<string>>()))
            .Returns(Task.CompletedTask);

        var service = new ProductLookupFlowService(
            toolClient.Object,
            preferences.Object,
            Mock.Of<ILogger<ProductLookupFlowService>>());

        var response = await service.HandleAsync(
            "conv-ref-lookup",
            "đi làm thì sao",
            new ParsedIntent { IntentType = "followup", IsFollowUp = true, ForWork = true },
            new CustomerPreferenceProfile
            {
                ActiveFlow = ChatFlowType.ProductLookup,
                LastLookupProductId = product.Id,
                LastLookupProductName = product.Ten,
                LastMentionedProducts = new List<string> { product.Ten }
            });

        response.Should().NotBeNull();
        response!.Reply.Should().Contain("Honda Vision");
        response.Reply.Should().Contain("đi làm");
        response.Products.Should().ContainSingle(x => x.Ten == "Honda Vision");
    }
    [Fact]
    public async Task HandleAsync_ShouldAnswerScooterCategoryQuestionForSuzukiAddress()
    {
        var product = new ProductSummaryDto
        {
            Id = 20,
            Ten = "Suzuki Address 110",
            ThuongHieu = "Suzuki",
            Loai = "Tay Ga",
            Gia = 28_000_000m,
            SoLuong = 3,
            CC = 110
        };

        var toolClient = new Mock<IWebBanXeMayToolClient>();
        toolClient
            .Setup(x => x.SearchProductsAsync(It.IsAny<string>(), It.IsAny<int>()))
            .ReturnsAsync(new ProductSearchResponseDto
            {
                Count = 1,
                Items = new List<ProductSummaryDto> { product }
            });
        toolClient
            .Setup(x => x.GetProductDetailAsync(product.Id))
            .ReturnsAsync((ProductDetailDto?)null);

        var preferences = new Mock<IConversationPreferenceService>();
        preferences
            .Setup(x => x.SaveProductLookupContextAsync(
                It.IsAny<string>(),
                product.Id,
                product.Ten,
                It.IsAny<IEnumerable<string>>()))
            .Returns(Task.CompletedTask);

        var service = new ProductLookupFlowService(
            toolClient.Object,
            preferences.Object,
            Mock.Of<ILogger<ProductLookupFlowService>>());

        var response = await service.HandleAsync(
            "conv-address-category",
            "xe suzuki address 110 co phai xe tay ga khong",
            new ParsedIntent { IntentType = "product_lookup", LookupField = "detail" },
            new CustomerPreferenceProfile());

        response.Should().NotBeNull();
        response!.Reply.Should().Contain("Suzuki Address 110");
        response.Reply.Should().Contain("Đúng");
        response.Reply.Should().Contain("Tay Ga");
        response.Reply.Should().NotContain("Giá:");
        response.Reply.Should().NotContain("Ưu điểm");
        response.Reply.Should().NotContain("Nhược điểm");
        response.Products.Should().ContainSingle(x => x.Ten == "Suzuki Address 110");
    }
}
