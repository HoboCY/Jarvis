using Jarvis.Domain.Skills;
using Xunit;

namespace Jarvis.Domain.Tests;

public sealed class SkillAndSecretTests
{
    [Fact]
    public void AgentSkillUpdateByAgentDowngradesTrustWhenScriptOrSecretsChange()
    {
        var skill = AgentSkill.Create(
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            "  Invoice-Summary  ",
            "  Invoice Summary  ",
            "Summarize PDFs",
            "Run python script",
            SkillRuntimeKind.Python3,
            "print('v1')",
            "[\"OPENAI_API_KEY\"]",
            SkillTrustMode.TrustedAutoRun,
            enabled: true,
            nowMs: 1_000);

        Assert.Equal("invoice-summary", skill.Slug);
        Assert.Equal(SkillTrustMode.TrustedAutoRun, skill.TrustMode);

        // Changing only title/description keeps trust mode.
        skill.UpdateByAgent(
            "Invoice Summary v2",
            "Updated description",
            "Run python script",
            SkillRuntimeKind.Python3,
            "print('v1')",
            "[\"OPENAI_API_KEY\"]",
            enabled: true,
            nowMs: 2_000);
        Assert.Equal(SkillTrustMode.TrustedAutoRun, skill.TrustMode);

        // Changing script content automatically resets trust to RequireApproval.
        skill.UpdateByAgent(
            "Invoice Summary v3",
            "Updated description",
            "Run python script",
            SkillRuntimeKind.Python3,
            "print('v2')",
            "[\"OPENAI_API_KEY\"]",
            enabled: true,
            nowMs: 3_000);
        Assert.Equal(SkillTrustMode.RequireApproval, skill.TrustMode);

        // Re-trust and test secret change downgrade.
        skill.SetTrustMode(SkillTrustMode.TrustedAutoRun, 4_000);
        skill.UpdateByAgent(
            "Invoice Summary v3",
            "Updated description",
            "Run python script",
            SkillRuntimeKind.Python3,
            "print('v2')",
            "[\"GITHUB_TOKEN\"]",
            enabled: true,
            nowMs: 5_000);
        Assert.Equal(SkillTrustMode.RequireApproval, skill.TrustMode);
    }

    [Fact]
    public void UserSecretCreateAndUpdateNormalizeNameAndDescription()
    {
        var secret = UserSecret.Create(
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            "  GITHUB_TOKEN  ",
            "protected-cipher-1",
            "  Personal access token  ",
            10_000);

        Assert.Equal("GITHUB_TOKEN", secret.Name);
        Assert.Equal("protected-cipher-1", secret.ProtectedValue);
        Assert.Equal("Personal access token", secret.Description);

        secret.Update("protected-cipher-2", null, 20_000);
        Assert.Equal("protected-cipher-2", secret.ProtectedValue);
        Assert.Null(secret.Description);
        Assert.Equal(20_000, secret.UpdatedAtMs);
    }
}
