using System.Text.Json;
using System.Text.Json.Serialization;

namespace Monitor.Core;

public sealed record ResetEvent(string Id, string Kind, string ResetType, DateTimeOffset? EffectiveAt,
    DateTimeOffset? AnnouncedAt, string? Text, JsonElement Raw)
{
    // 扩展字段仍从原始快照读取，旧 events.json 无需重写即可展示已有公告。
    [JsonIgnore] public bool IsSchedule => Kind == "reset_scheduled";
    [JsonIgnore] public string? SignalId => ReadString(Raw, "signalId");
    [JsonIgnore] public string? Translation => ReadString(Raw, "translatedText");
    [JsonIgnore] public string? ScheduleState => ReadString(Raw, "scheduleState");
    [JsonIgnore] public bool IsPending => IsSchedule && ScheduleState == "pending";
    [JsonIgnore] public bool IsRollingOut => IsPending && RolloutAt.HasValue;
    [JsonIgnore] public DateTimeOffset? RolloutAt => ReadTime(Raw, "rolloutAnnouncedAt");
    [JsonIgnore] public DateTimeOffset? WindowStart => ReadTime(Field(Raw, "scheduleWindow"), "startAt");
    [JsonIgnore] public DateTimeOffset? WindowEnd => ReadTime(Field(Raw, "scheduleWindow"), "endAt");
    [JsonIgnore] public bool DateOnly => ReadString(Raw, "schedulePrecision") == "date";
    [JsonIgnore] public bool IsDeadline => ReadString(Raw, "scheduleConstraint") == "deadline";
    [JsonIgnore] public DateTimeOffset? CompletedAt => ReadTime(Raw, "completedAt");
    [JsonIgnore] public string? CompletionRecordId => ReadString(Raw, "completionRecordId");
    [JsonIgnore] public string? AuthorName => ReadString(Field(Raw, "author"), "displayName");
    [JsonIgnore] public string? SourceUrl => ReadString(Field(Raw, "source"), "url");
    [JsonIgnore] public string? SourceHandle => ReadString(Field(Raw, "source"), "handle");
    [JsonIgnore] public string? SourceOrigin => ReadString(Field(Raw, "source"), "origin");
    [JsonIgnore] public string[] Plans => ReadArray(Field(Raw, "scope"), "plans");
    [JsonIgnore] public string[] Windows => ReadArray(Field(Raw, "scope"), "windows");
    [JsonIgnore] public string[] RelatedIds => ReadArray(Raw, "relatedRecordIds");
    [JsonIgnore] public double? Confidence => Field(Raw, "confidence") is { ValueKind: JsonValueKind.Number } number &&
        number.TryGetDouble(out var score) && score is >= 0 and <= 1 ? score : null;

    // 同一信号可能更换来源帖子，也可能从预告推进到发放、完成。每个阶段独立去重。
    [JsonIgnore] public string Stage => !IsSchedule ? "completed" : IsRollingOut ? "rollout" : "scheduled";
    [JsonIgnore] public string RecordKey => $"{Stage}:id:{Id}";
    [JsonIgnore] public string SignalKey => SignalId is null ? RecordKey : $"{Stage}:signal:{SignalId}";

    private static JsonElement Field(JsonElement parent, string name)
    {
        return parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) ? value : default;
    }

    private static string? ReadString(JsonElement parent, string name)
    {
        var value = Field(parent, name);
        return value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString()) ? value.GetString() : null;
    }

    private static DateTimeOffset? ReadTime(JsonElement parent, string name)
    {
        var value = Field(parent, name);
        return value.ValueKind == JsonValueKind.String && value.TryGetDateTimeOffset(out var time) ? time : null;
    }

    private static string[] ReadArray(JsonElement parent, string name)
    {
        var value = Field(parent, name);
        if (value.ValueKind != JsonValueKind.Array)
        {
            return [];
        }
        return value.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String)
            .Select(item => item.GetString()!).Where(text => !string.IsNullOrWhiteSpace(text)).ToArray();
    }
}

public sealed record RecordPage(ResetEvent[] Items, int Page, bool HasNext);

public sealed class ApiException : Exception
{
    public ApiException(string message, int? statusCode = null, TimeSpan? retryAfter = null)
        : this(message, statusCode, retryAfter, null)
    {
    }

    public ApiException(string message, int? statusCode, TimeSpan? retryAfter, Exception? innerException)
        : base(message, innerException)
    {
        StatusCode = statusCode;
        RetryAfter = retryAfter;
    }

    public int? StatusCode { get; }
    public TimeSpan? RetryAfter { get; }
}
