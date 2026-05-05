using Chatbot.API.Helpers;
using FluentAssertions;
using System.Text.Json;

namespace Chatbot.API.Tests.Support;

public class HumanSupportHelperTests
{
    [Fact]
    public void HumanSupportKeywords_ShouldLoadSharedFrontendConfig()
    {
        var path = Path.Combine(
            AppContext.BaseDirectory,
            "..",
            "..",
            "..",
            "..",
            "WebBanXeMay",
            "wwwroot",
            "config",
            "human-support-keywords.json");

        var sharedKeywords = JsonSerializer.Deserialize<string[]>(File.ReadAllText(path));

        HumanSupportHelper.HumanSupportKeywords.Should().BeEquivalentTo(sharedKeywords);
    }

    [Theory]
    [InlineData("Tôi muốn gặp nhân viên")]
    [InlineData("Liên hệ shop giúp tôi")]
    [InlineData("Xe bị lỗi cần bảo hành")]
    [InlineData("Tôi muốn nói chuyện với người thật")]
    public void LooksLikeHumanSupportOrAfterSalesRequest_ShouldDetectSupportRequests(string message)
    {
        var result = HumanSupportHelper.LooksLikeHumanSupportOrAfterSalesRequest(message);

        result.Should().BeTrue();
    }

    [Fact]
    public void BuildReply_ShouldUseTelegramInstruction_WhenChannelIsTelegram()
    {
        var reply = HumanSupportHelper.BuildReply("gặp nhân viên", "telegram");

        reply.Should().Contain("menu Telegram");
        reply.Should().NotContain("**Gặp nhân viên**");
    }

    [Fact]
    public void ShouldSuggestHumanSupport_ShouldDetectSupportKeywordsInReplyText()
    {
        var result = HumanSupportHelper.ShouldSuggestHumanSupport(
            "Tôi muốn hỏi thêm",
            "Với vấn đề bảo hành hoặc lỗi xe, nhân viên cần kiểm tra chi tiết.");

        result.Should().BeTrue();
    }

    [Fact]
    public void ShouldSuggestHumanSupport_ShouldReturnFalse_WhenNoSupportKeywordsExist()
    {
        var result = HumanSupportHelper.ShouldSuggestHumanSupport(
            "xe ga dưới 40 triệu",
            "Mình gợi ý một số mẫu xe phù hợp cho bạn.");

        result.Should().BeFalse();
    }

    [Fact]
    public void AppendTelegramSupportLink_ShouldAppendChatUrl_WhenAvailable()
    {
        var reply = HumanSupportHelper.AppendTelegramSupportLink(
            "Bạn bấm Gặp nhân viên nhé.",
            "https://example.com/Chat/Index");

        reply.Should().Contain("Mở chat CSKH: https://example.com/Chat/Index");
    }
}
