using Microsoft.Data.Sqlite;
using Vigilo.Core.Health;

namespace Vigilo.Storage;

/// <summary>
/// Bir sağlık değerlendirmesi: kuralları çalıştırır, olay ve durumları kaydeder, bekleyen (ertelenmiş dahil) olaylardan
/// şimdi gösterilecekleri döndürür. Kayıt iş parçacığında çalışır (StorageWorker.Post). Kural durumları ilk çalışmada
/// veritabanından okunur ve bellekte tutulur.
/// </summary>
public sealed class HealthJob(IReadOnlyList<IHealthRule> rules)
{
    private Dictionary<string, RuleState>? _states;
    private long _lastDailyDay = -1;

    /// <summary>
    /// Ertelenmiş bir uyarı en fazla bu kadar sonra gösterilir; daha eskisi yalnızca kayıtta kalır. Boşta yük anlık bir
    /// durumu anlatır ("şu an boşta ama ..."), saatler sonra gösterilirse yanıltır; bu yüzden sınırı kısa.
    /// </summary>
    public static TimeSpan DeferLimit(HealthKind kind) => kind == HealthKind.IdleLoad ? TimeSpan.FromHours(1) : TimeSpan.FromHours(12);

    /// <param name="localNow">Sessiz saat kontrolü için yerel saat.</param>
    /// <returns>Şimdi gösterilmesi gereken olaylar; bunlar gösterilmiş olarak işaretlenir.</returns>
    public IReadOnlyList<HealthEvent> Run(VigiloDatabase db, HealthInput input, NotificationSettings settings, TimeOnly localNow)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(settings);
        var store = new HealthStore(db);
        _states ??= store.LoadStates();

        // Günlük kurallar (sıcaklık kayması) günde bir kez, dakikalık geçmişle çalışır. Tam ekrandayken (oyun) bu
        // okuma ertelenir; gün, ancak başarılı bir değerlendirmeden sonra tamamlanmış sayılır. Saat geri alınırsa
        // (day < _lastDailyDay) de yeniden çalışır; bu zararsız.
        long day = input.NowUnix / 86_400;
        bool daily = day != _lastDailyDay && !input.FullScreen
            && input.Sensors.GpuKey is not null && input.Sensors.GpuTempKey is not null;
        if (daily)
        {
            long from = input.NowUnix - (Core.Health.Rules.TempDriftRule.ReferenceDays * 86_400L);
            input = input with
            {
                GpuMinutes = MinuteHistory.LoadTempPairs(db.Connection, input.Sensors.GpuKey!, input.Sensors.GpuTempKey!, from, input.NowUnix),
            };
        }

        var findings = new List<HealthFinding>();
        bool dailyFailed = false;
        foreach (var rule in rules)
        {
            int before = findings.Count;
            try
            {
                rule.Evaluate(input, findings);
            }
            catch (SqliteException) when (daily)
            {
                // Geçmiş okunamadı: yalnızca bu kuralın bulguları atılır, diğer kurallar etkilenmez; sonraki turda yeniden denenir.
                findings.RemoveRange(before, findings.Count - before);
                dailyFailed = true;
            }
        }

        if (daily && !dailyFailed)
        {
            _lastDailyDay = day;
        }

        var result = HealthEngine.Process(findings, _states, input.NowUnix);
        store.Save(result);
        foreach (var state in result.States)
        {
            _states[state.RuleKey] = state;
        }

        var show = new List<HealthEvent>();
        var done = new List<long>();
        foreach (var (id, e) in store.Unnotified())
        {
            if (input.NowUnix - e.Ts > (long)DeferLimit(e.Kind).TotalSeconds)
            {
                done.Add(id); // Bayatladı: kayıtta kalır, gösterilmez.
                continue;
            }

            switch (NotificationPolicy.Decide(e, settings, localNow, input.FullScreen))
            {
                case NotifyDecision.Show:
                    done.Add(id);
                    show.Add(e);
                    break;
                case NotifyDecision.Drop:
                    done.Add(id);
                    break;
            }
        }

        // Tek işlemde işaretlenir; yarıda kalırsa hiçbiri işaretlenmez ve bir sonraki turda yeniden denenir.
        store.MarkNotified(done);
        return show;
    }
}
