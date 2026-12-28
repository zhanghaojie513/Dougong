using System.Text.Json;
using Xunit;

namespace Dougong.Evolution.Tests;

public sealed class RepositoryStrategyOperationTests
{
    private static RepositorySuggestion CreateSuggestion(string target)
    {
        var expected = new RepositoryRange("control.py",2,2,"    return 0");
        return new RepositorySuggestion(["abc123", "def456"], null!, null!, target, expected);
    }

    private static JsonElement Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    [Fact]
    public void TryCompile_ReturnsNull_ForRegularEdits()
    {
        var submission = Parse("""
            {"edits":[{"op":"insert","target":"u1","lines":[{"depth":0,"code":"if x < 0:"}]}]}
            """);

        Assert.Null(RepositoryStrategyOperation.TryCompile(submission, CreateSuggestion("u1")));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"edits":"not-an-array"}""")]
    public void TryCompile_ReturnsNull_WhenNoStrategyEditPresent(string json)
    {
        Assert.Null(RepositoryStrategyOperation.TryCompile(Parse(json), CreateSuggestion("u1")));
    }

    [Fact]
    public void TryCompile_ReturnsExpected_ForValidStrategySubmission()
    {
        var suggestion = CreateSuggestion("u1");
        var submission = Parse("""
            {"edits":[{"op":"apply_strategy","target":"u1","lines":[]}]}
            """);

        var result = RepositoryStrategyOperation.TryCompile(submission, suggestion);

        Assert.NotNull(result);
        var single = Assert.Single(result);
        Assert.Equal(suggestion.Expected, single);
    }

    [Fact]
    public void TryCompile_Throws_WhenSuggestionIsNull()
    {
        var submission = Parse("""
            {"edits":[{"op":"apply_strategy","target":"u1","lines":[]}]}
            """);

        Assert.Throws<InvalidDataException>(() => RepositoryStrategyOperation.TryCompile(submission, null));
    }

    [Fact]
    public void TryCompile_Throws_WhenTargetDoesNotMatchSuggestion()
    {
        var submission = Parse("""
            {"edits":[{"op":"apply_strategy","target":"u2","lines":[]}]}
            """);

        Assert.Throws<InvalidDataException>(() =>
            RepositoryStrategyOperation.TryCompile(submission, CreateSuggestion("u1")));
    }

    [Fact]
    public void TryCompile_Throws_WhenLinesIsNotEmpty()
    {
        var submission = Parse("""
            {"edits":[{"op":"apply_strategy","target":"u1","lines":[{"depth":0,"code":"return None"}]}]}
            """);

        Assert.Throws<InvalidDataException>(() =>
            RepositoryStrategyOperation.TryCompile(submission, CreateSuggestion("u1")));
    }

    [Fact]
    public void TryCompile_Throws_WhenMixedWithAnotherEdit()
    {
        var submission = Parse("""
            {"edits":[
                {"op":"apply_strategy","target":"u1","lines":[]},
                {"op":"delete","target":"u2","lines":[]}
            ]}
            """);

        Assert.Throws<InvalidDataException>(() =>
            RepositoryStrategyOperation.TryCompile(submission, CreateSuggestion("u1")));
    }

    [Theory]
    [InlineData("""{"edits":[{"op":"apply_strategy","target":"u1","lines":[]}],"extra":true}""")]
    [InlineData("""{"edits":[{"op":"apply_strategy","target":"u1","lines":[],"extra":1}]}""")]
    [InlineData("""{"edits":[{"op":"apply_strategy","target":"u1"}]}""")]
    [InlineData("""{"edits":[{"op":"apply_strategy","target":"u1","lines":null}]}""")]
    [InlineData("""{"edits":[{"op":"apply_strategy","target":123,"lines":[]}]}""")]
    [InlineData("""{"edits":[{"op":"apply_strategy","target":"u1","op":"apply_strategy","lines":[]}]}""")]
    [InlineData("""{"edits":[{"op":"apply_strategy","target":"u1","target":"u2","lines":[]}]}""")]
    [InlineData("""{"edits":[],"edits":[{"op":"apply_strategy","target":"u1","lines":[]}]}""")]
    public void TryCompile_Throws_ForMalformedOrSpoofedStrategySubmissions(string json)
    {
        Assert.Throws<InvalidDataException>(() =>
            RepositoryStrategyOperation.TryCompile(Parse(json), CreateSuggestion("u1")));
    }
}
