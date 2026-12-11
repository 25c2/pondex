namespace pondex.Project;

internal sealed class TriggerEnableRules(IReadOnlyList<SoundDefinition> sounds)
{
    internal const int MaxElapsedSeconds = 7 * 24 * 60 * 60;
    private static readonly TimeSpan MaxElapsed = TimeSpan.FromSeconds(MaxElapsedSeconds);
    private readonly HashSet<Guid> _soundIds = sounds.Select(sound => sound.Id).ToHashSet();
    private readonly ILookup<string, Guid> _groupMembers = sounds
        .Where(sound => !string.IsNullOrWhiteSpace(sound.Group))
        .ToLookup(sound => sound.Group, sound => sound.Id, StringComparer.OrdinalIgnoreCase);

    private static bool IsSoundPlayback(TriggerDefinition trigger) =>
        trigger.Action == TriggerAction.Play && trigger.TriggerType is TriggerType.SoundEnded or TriggerType.SoundElapsed;

    internal string? PlaybackCycleProblem(TriggerDefinition trigger, IEnumerable<TriggerDefinition> triggers)
    {
        if (!IsSoundPlayback(trigger) || trigger.Parameters.SourceSoundId is not { } source) { return null; }
        var pending = new Stack<Guid>();
        var visited = new HashSet<Guid>();
        var expandedGroups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddTargets(TriggerDefinition edge)
        {
            if (string.IsNullOrWhiteSpace(edge.TargetGroup))
            {
                pending.Push(edge.TargetSoundId);
            }
            else if (expandedGroups.Add(edge.TargetGroup))
            {
                foreach (var target in _groupMembers[edge.TargetGroup]) { pending.Push(target); }
            }
        }

        AddTargets(trigger);
        var connections = triggers.Where(other => other.Id != trigger.Id && other.Enabled && !other.TargetGroupOnHold && IsSoundPlayback(other))
            .ToLookup(other => other.Parameters.SourceSoundId);
        while (pending.TryPop(out var soundId))
        {
            if (soundId == source) { return "再生イベントが循環する条件"; }
            if (!visited.Add(soundId)) { continue; }
            foreach (var other in connections[soundId])
            {
                AddTargets(other);
            }
        }
        return null;
    }

    internal string? GetProblem(TriggerDefinition trigger, IEnumerable<TriggerDefinition>? triggers = null)
    {
        if (trigger.TargetGroupOnHold) { return "保留中の対象"; }
        if (!Enum.IsDefined(trigger.Action) || !Enum.IsDefined(trigger.TriggerType)) { return "不明な条件・操作"; }
        if (string.IsNullOrWhiteSpace(trigger.TargetGroup)
                ? trigger.TargetSoundId == Guid.Empty || !_soundIds.Contains(trigger.TargetSoundId)
                : !_groupMembers.Contains(trigger.TargetGroup))
        {
            return "対象音源・グループの欠落";
        }
        if (trigger.TriggerType is TriggerType.SoundEnded or TriggerType.SoundElapsed
            && (trigger.Parameters.SourceSoundId is not { } source || source == Guid.Empty || !_soundIds.Contains(source)))
        {
            return "条件音源の欠落";
        }
        if ((trigger.TriggerType == TriggerType.ClockTime && trigger.Parameters.ClockTime is null)
            || (trigger.TriggerType is TriggerType.StopwatchElapsed or TriggerType.SoundElapsed
                && (trigger.Parameters.Elapsed is not { } elapsed || elapsed < TimeSpan.Zero || elapsed > MaxElapsed)))
        {
            return "時刻・経過時間の未指定または範囲外";
        }
        return PlaybackCycleProblem(trigger, triggers ?? []);
    }
}
