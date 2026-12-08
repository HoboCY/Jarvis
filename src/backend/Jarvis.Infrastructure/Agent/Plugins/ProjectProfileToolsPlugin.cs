using System.Text.Json;
using Jarvis.Application.Workspaces;
using Jarvis.Contracts;
using Microsoft.Extensions.AI;

namespace Jarvis.Infrastructure.Agent.Plugins;

public sealed class ProjectProfileToolsPlugin(ProjectProfileService profileService) : IAgentToolPlugin
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public string Name => "project-profiles";

    public IReadOnlyList<AITool> CreateTools(JarvisAgentTurnContext context)
    {
        var listProfiles = AIFunctionFactory.Create(
            async (CancellationToken cancellationToken = default) =>
            {
                var result = await profileService.ListAsync(context.Request.UserId, cancellationToken);
                context.RecordAction(new TextAgentActionResult(
                    "list_project_profiles",
                    true,
                    Detail: $"count={result.Items.Count}"));
                return JsonSerializer.Serialize(result, JsonOptions);
            },
            name: "list_project_profiles",
            description: "List the user's saved project workspace presets (name, rootPath, and permissions).");

        return [listProfiles];
    }
}
