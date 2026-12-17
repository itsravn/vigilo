namespace Vigilo.Core.Health;

/// <summary>
/// Bulguları önceki durumlarla birleştirir: hangi olayların kaydedileceğini ve yeni durumları döndürür.
/// Bulgusu gelmeyen anahtarların durumu değişmez (ör. sensörü bu turda okunamayan kural).
/// Saf hesaplama; veritabanı ve saat dışarıdan gelir.
/// </summary>
public static class HealthEngine
{
    public static HealthRunResult Process(
        IReadOnlyList<HealthFinding> findings,
        IReadOnlyDictionary<string, RuleState> states,
        long nowUnix)
    {
        ArgumentNullException.ThrowIfNull(findings);
        ArgumentNullException.ThrowIfNull(states);
        var events = new List<HealthEvent>();
        var changed = new List<RuleState>();
        foreach (var finding in findings)
        {
            states.TryGetValue(finding.RuleKey, out var previous);
            var (next, emit) = EventGate.Apply(finding, previous, nowUnix);
            if (emit is not null)
            {
                events.Add(emit);
            }

            // Hiç açılmamış anahtar için durum satırı yazılmaz.
            bool changedState = previous is null ? next.Active : next != previous;
            if (changedState)
            {
                changed.Add(next);
            }
        }

        return new HealthRunResult(events, changed);
    }
}
