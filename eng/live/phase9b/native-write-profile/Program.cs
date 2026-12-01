using System.Text.Json;
using Jarvis.Application.Devices;
using Jarvis.DeviceNode.Codex;

var policy = CapabilityPolicy.Create(new CapabilityEnvelope(ReadFiles: true, WriteFiles: true, AllowedRoots: [args[0]]));
var profile = CodexTaskPermissionProfile.Create(Guid.NewGuid(), policy);
var environment = policy.BuildMinimalEnvironment(new Dictionary<string, string> { ["CODEX_HOME"] = args[1] });
Console.Write(JsonSerializer.Serialize(new { profile.Id, profile.CliConfigOverrides, Environment = environment }));
