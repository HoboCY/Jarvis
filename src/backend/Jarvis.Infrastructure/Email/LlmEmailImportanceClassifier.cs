using System.Text.Json;
using Jarvis.Application.Email;
using Jarvis.Contracts;
using Jarvis.Infrastructure.Agent;
using Microsoft.Extensions.AI;

namespace Jarvis.Infrastructure.Email;

public sealed class LlmEmailImportanceClassifier(ITextAgentChatClientFactory chatClientFactory) : IEmailImportanceClassifier
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    public async Task<IReadOnlyList<EmailImportanceDecision>> ClassifyAsync(
        IReadOnlyList<EmailImportanceCandidate> candidates,
        IReadOnlyList<string> vipSenders,
        IReadOnlyList<string> importantKeywords,
        CancellationToken cancellationToken)
    {
        if (candidates.Count == 0)
        {
            return Array.Empty<EmailImportanceDecision>();
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(25));

        var indexed = candidates.Select((candidate, index) => new
        {
            id = index.ToString(System.Globalization.CultureInfo.InvariantCulture),
            provider = candidate.Provider.ToString().ToLowerInvariant(),
            from = Truncate(candidate.From, 120),
            subject = Truncate(candidate.Subject, 160),
            snippet = Truncate(candidate.Snippet, 220),
            labels = candidate.Labels.Take(5).ToArray()
        }).ToArray();

        var systemPrompt = """
            你是 Jarvis 的邮件重要性分类器。请判断每封未读邮件是否值得立即弹窗提醒用户。
            只输出严格 JSON 数组，不要输出任何额外文字或代码块标记之外的内容。
            每个元素格式：{"id":"输入id","level":"low|normal|high|urgent","reason":"不超过36字的中文判断依据"}
            判定标准：
            - urgent：安全告警、明确今日/近期截止、老板/客户/HR/财务紧急催办、重要面试/Offer。
            - high：需要用户本人回复或处理的事务、账单/发票/合同/重要日程变更。
            - normal：一般工作通知、非紧急信息同步。
            - low：营销推广、订阅简报、验证码、自动系统通知、可忽略邮件。
            """;

        var userPayload = JsonSerializer.Serialize(new
        {
            vipSenders,
            importantKeywords,
            emails = indexed
        }, JsonOptions);

        using var chatClient = chatClientFactory.CreateChatClient();
        var response = await chatClient.GetResponseAsync(
            [
                new ChatMessage(ChatRole.System, systemPrompt),
                new ChatMessage(ChatRole.User, userPayload)
            ],
            cancellationToken: timeoutCts.Token);

        var rawText = StripCodeFences(response.Text);
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return Array.Empty<EmailImportanceDecision>();
        }

        List<ClassifierItem>? items;
        try
        {
            items = JsonSerializer.Deserialize<List<ClassifierItem>>(rawText, JsonOptions);
        }
        catch (JsonException)
        {
            return Array.Empty<EmailImportanceDecision>();
        }

        if (items is null || items.Count == 0)
        {
            return Array.Empty<EmailImportanceDecision>();
        }

        var decisions = new List<EmailImportanceDecision>(items.Count);
        foreach (var item in items)
        {
            if (string.IsNullOrWhiteSpace(item.Id)
                || !int.TryParse(item.Id.Trim(), out var idx)
                || idx < 0
                || idx >= candidates.Count)
            {
                continue;
            }

            var candidate = candidates[idx];
            var level = ParseLevel(item.Level);
            var reason = string.IsNullOrWhiteSpace(item.Reason) ? "AI 综合判定" : Truncate(item.Reason.Trim(), 80);
            decisions.Add(new EmailImportanceDecision(candidate.Provider, candidate.MessageId, level, reason));
        }

        return decisions;
    }

    private static EmailImportanceLevel ParseLevel(string? value) =>
        value?.Trim().ToLowerInvariant() switch
        {
            "urgent" => EmailImportanceLevel.Urgent,
            "high" => EmailImportanceLevel.High,
            "low" => EmailImportanceLevel.Low,
            _ => EmailImportanceLevel.Normal
        };

    private static string StripCodeFences(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var trimmed = text.Trim();
        if (trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            var firstNewline = trimmed.IndexOf('\n');
            if (firstNewline >= 0)
            {
                trimmed = trimmed[(firstNewline + 1)..];
            }
            var lastFence = trimmed.LastIndexOf("```", StringComparison.Ordinal);
            if (lastFence >= 0)
            {
                trimmed = trimmed[..lastFence];
            }
        }

        return trimmed.Trim();
    }

    private static string Truncate(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var trimmed = value.Trim();
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }

    private sealed class ClassifierItem
    {
        public string? Id { get; set; }

        public string? Level { get; set; }

        public string? Reason { get; set; }
    }
}
