using Chatbot.API.Helpers;
using FluentAssertions;

namespace Chatbot.API.Tests.Support;

public class HumanSupportHelperTests
{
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
    public void AppendTelegramSupportLink_ShouldAppendChatUrl_WhenAvailable()
    {
        var reply = HumanSupportHelper.AppendTelegramSupportLink(
            "Bạn bấm Gặp nhân viên nhé.",
            "https://example.com/Chat/Index");

        reply.Should().Contain("Mở chat CSKH: https://example.com/Chat/Index");
    }
}
