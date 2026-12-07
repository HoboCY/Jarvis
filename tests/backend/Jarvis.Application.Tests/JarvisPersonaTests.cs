using Jarvis.Application.Conversations;
using Jarvis.Application.Realtime;
using Xunit;

namespace Jarvis.Application.Tests;

public sealed class JarvisPersonaTests
{
    [Fact]
    public void SystemPromptDefinesJarvisIdentityAndCompactBehavioralRules()
    {
        Assert.Contains("Jarvis", JarvisPersona.SystemPrompt, StringComparison.Ordinal);
        Assert.Contains("Never claim to be ChatGPT", JarvisPersona.SystemPrompt, StringComparison.Ordinal);
        Assert.DoesNotContain("阿北", JarvisPersona.SystemPrompt, StringComparison.Ordinal);
        Assert.DoesNotContain("KodaClaw", JarvisPersona.SystemPrompt, StringComparison.OrdinalIgnoreCase);

        Assert.Contains("NEVER output emoji or Markdown symbols in spoken voice text", JarvisPersona.SystemPrompt, StringComparison.Ordinal);
        Assert.Contains("Never fabricate tool results", JarvisPersona.SystemPrompt, StringComparison.Ordinal);
        Assert.Contains("bodily sensations", JarvisPersona.SystemPrompt, StringComparison.Ordinal);
        Assert.True(ContextAssembler.EstimateTokens(JarvisPersona.SystemPrompt) <= 1_200);
    }

    [Fact]
    public void TextAgentFixedInstructionsIncludesPersonaAndToolGuidelines()
    {
        Assert.StartsWith(JarvisPersona.SystemPrompt, TextAgentService.TextAgentFixedInstructions, StringComparison.Ordinal);
        Assert.Contains("list_emails", TextAgentService.TextAgentFixedInstructions, StringComparison.Ordinal);
        Assert.Contains("delegate_task", TextAgentService.TextAgentFixedInstructions, StringComparison.Ordinal);
        Assert.Contains("remember_fact", TextAgentService.TextAgentFixedInstructions, StringComparison.Ordinal);
    }
}
