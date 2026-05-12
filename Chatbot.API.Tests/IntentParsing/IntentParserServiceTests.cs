using Chatbot.API.Services;
using Chatbot.API.Services.Interfaces;
using FluentAssertions;
using Moq;
using Xunit;

namespace Chatbot.API.Tests.IntentParsing;

public class IntentParserServiceTests
{
    private readonly IntentParserService _parser;

    public IntentParserServiceTests()
    {
        var productNameResolver = new Mock<IProductNameResolverService>();
        productNameResolver
            .Setup(x => x.ResolveMentionedProductNamesAsync(It.IsAny<string>(), It.IsAny<int>()))
            .ReturnsAsync(new List<string>());

        _parser = new IntentParserService(productNameResolver.Object);
    }

    [Fact]
    public async Task ParseAsync_ShouldTreatBrandsAfterNegationAsExclusions()
    {
        var intent = await _parser.ParseAsync("tu van xe ga nhung khong honda yamaha");

        intent.Category.Should().Be("xe ga");
        intent.Brand.Should().BeNull();
        intent.ExcludedBrands.Should().Contain("Honda");
        intent.ExcludedBrands.Should().Contain("Yamaha");
        intent.IntentType.Should().Be("recommend");
        intent.IsOpenRecommendation.Should().BeTrue();
    }

    [Fact]
    public async Task ParseAsync_ShouldKeepPositiveBrandWhenDifferentBrandIsNegated()
    {
        var intent = await _parser.ParseAsync("muon yamaha nhung khong honda");

        intent.Brand.Should().Be("Yamaha");
        intent.ExcludedBrands.Should().Contain("Honda");
        intent.ExcludedBrands.Should().NotContain("Yamaha");
    }

    [Fact]
    public async Task ParseAsync_ShouldResolveComplexGenderCorrection()
    {
        var intent = await _parser.ParseAsync("khong phai nu nua gio tu van xe cho nam");

        intent.Target.Should().Be("nam");
        intent.PrefersMaleStyle.Should().BeTrue();
        intent.PrefersFemaleStyle.Should().BeFalse();
    }

    [Fact]
    public async Task ParseAsync_ShouldHandleCategoryAndBrandExclusionsInComplexSentence()
    {
        var intent = await _parser.ParseAsync("tu van xe ga tru xe so dung goi y honda");

        intent.Category.Should().Be("xe ga");
        intent.ExcludedCategories.Should().ContainSingle();
        intent.ExcludedCategories.Single().Should().Contain("xe");
        intent.ExcludedBrands.Should().Contain("Honda");
        intent.Brand.Should().BeNull();
    }

    [Theory]
    [InlineData("co xe nao khac honda khong", "Honda")]
    [InlineData("co xe nao khac yamaha khong", "Yamaha")]
    [InlineData("co mau nao khac suzuki khong", "Suzuki")]
    [InlineData("co con nao khac sym khong", "SYM")]
    [InlineData("co lua chon nao khac piaggio khong", "Piaggio")]
    public async Task ParseAsync_ShouldTreatAlternativeBrandQuestionAsExclusion(
        string message,
        string excludedBrand)
    {
        var intent = await _parser.ParseAsync(message);

        intent.Brand.Should().BeNull();
        intent.ExcludedBrands.Should().Contain(excludedBrand);
    }

    [Theory]
    [InlineData("tu van xe khac khong phai honda", "Honda")]
    [InlineData("tu van xe khac khong phai yamaha", "Yamaha")]
    [InlineData("goi y mau khac khong phai suzuki", "Suzuki")]
    [InlineData("chon con khac khong phai sym", "SYM")]
    [InlineData("tim xe khac khong phai piaggio", "Piaggio")]
    public async Task ParseAsync_ShouldTreatAlternativeRecommendationWithNegatedBrandAsExclusion(
        string message,
        string excludedBrand)
    {
        var intent = await _parser.ParseAsync(message);

        intent.Brand.Should().BeNull();
        intent.ExcludedBrands.Should().Contain(excludedBrand);
        intent.IntentType.Should().Be("recommend");
    }
}
