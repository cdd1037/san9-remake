using San9.Content.Text;
using San9.Importer.San9PkTc101.Text;

namespace San9.Importer.San9PkTc101.Tests;

public sealed class MessageContentPolicyTests
{
    [Fact]
    public void ReviewedTailPreservesRandomBranchesAndParentReference()
    {
        byte[] body = [1, (byte)'S', 2, 0xca, (byte)'%', (byte)'2', (byte)'A', 5, 5, 5, (byte)'B', 5, 5, 5];
        byte[] raw = [.. body, 1, (byte)'J'];
        var source = new OriginalMessageParser().Parse(raw, "messages");
        var messages = new Dictionary<string, MessageDefinition>
        {
            ["messages.12712"] = source.Definition,
            ["parent"] = new([new MessageReference("messages.12712", true)])
        };
        Assert.False(source.SemanticsConfirmed);
        var audit = MessageContentPolicy.Apply("messages.12712", raw, "messages", messages);
        Assert.Equal("014A", audit!.DiscardedHex);
        var choice = Assert.IsType<MessageRandomChoice>(Assert.Single(messages["messages.12712"].Nodes));
        Assert.Equal("A", MessageMarkup.Static(choice.Choices[0].OfType<MessageLiteral>()));
        Assert.Equal("B", MessageMarkup.Static(choice.Choices[1].OfType<MessageLiteral>()));
        Assert.True(MessageGraph.Requirements("parent", messages).ReferencesValid);
        Assert.False(source.FullyParsed);
        Assert.Null(MessageContentPolicy.Apply("messages.999", raw, "messages", messages));
        Assert.Null(MessageContentPolicy.Apply("base-messages.7762", raw, "base-messages", messages));
    }

    [Fact]
    public void PolicyDoesNotHideOtherBodyErrorsOrUnexpectedTails()
    {
        Assert.Throws<InvalidDataException>(() => MessageContentPolicy.Apply("messages.12630",
            [2, 1, 0xee, 5, 5, 5, 1, (byte)'J'], "messages", new Dictionary<string, MessageDefinition>()));
        Assert.Throws<InvalidDataException>(() => MessageContentPolicy.Apply("messages.12630",
            [(byte)'A', 5, 5, 5, 1, (byte)'C'], "messages", new Dictionary<string, MessageDefinition>()));
    }
}
