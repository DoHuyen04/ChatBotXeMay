using Chatbot.API.Helpers;
using Chatbot.API.Models.Responses;
using Chatbot.API.Models.ToolApi;
using FluentAssertions;

namespace Chatbot.API.Tests.Helpers;

public class ChatProductCardMapperTests
{
    [Fact]
    public void FilterMentionedInReply_ShouldOnlyKeepProductsNamedInReply()
    {
        var products = new List<ProductSummaryDto>
        {
            Product(1, "Honda Vision"),
            Product(2, "Yamaha Latte"),
            Product(3, "Honda Lead")
        };

        var reply = """
            Mình gợi ý 2 mẫu này trước:
            - Honda Vision (32,000,000 VNĐ): dễ đi hằng ngày.
            - Yamaha Latte (38,000,000 VNĐ): hợp nếu cần cốp rộng.
            """;

        var result = ChatProductCardMapper.FilterMentionedInReply(products, reply, 5);

        result.Select(x => x.Ten).Should().Equal("Honda Vision", "Yamaha Latte");
    }

    [Fact]
    public void FilterMentionedInReply_ShouldReturnEmpty_WhenReplyDoesNotNameAnyProduct()
    {
        var products = new List<ProductSummaryDto>
        {
            Product(1, "Honda Vision"),
            Product(2, "Yamaha Latte")
        };

        var result = ChatProductCardMapper.FilterMentionedInReply(
            products,
            "Mình gợi ý một vài mẫu xe phù hợp cho nhu cầu đi lại hằng ngày.",
            5);

        result.Should().BeEmpty();
    }

    [Fact]
    public void FilterMentionedCardsInReply_ShouldOnlyKeepCardsNamedInReply()
    {
        var products = new List<ChatProductCard>
        {
            Card(1, "Honda Vision"),
            Card(2, "Yamaha Latte"),
            Card(3, "Honda Lead")
        };

        var result = ChatProductCardMapper.FilterMentionedCardsInReply(
            products,
            "Mình gợi ý Honda Lead và Yamaha Latte để bạn cân nhắc.",
            5);

        result.Select(x => x.Ten).Should().Equal("Yamaha Latte", "Honda Lead");
    }

    private static ProductSummaryDto Product(int id, string name)
    {
        return new ProductSummaryDto
        {
            Id = id,
            Ten = name,
            Slug = name.ToLowerInvariant().Replace(' ', '-'),
            Gia = 30_000_000m,
            SoLuong = 1,
            ThuongHieu = name.Split(' ')[0],
            Loai = "xe ga"
        };
    }

    private static ChatProductCard Card(int id, string name)
    {
        return new ChatProductCard
        {
            Id = id,
            Ten = name,
            Slug = name.ToLowerInvariant().Replace(' ', '-'),
            Gia = 30_000_000m,
            SoLuong = 1,
            ThuongHieu = name.Split(' ')[0],
            Loai = "xe ga"
        };
    }
}
