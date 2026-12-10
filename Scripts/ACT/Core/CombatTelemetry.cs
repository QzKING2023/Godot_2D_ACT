using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using ACTSpike.ACT.Combat;

namespace ACTSpike.ACT.Core;

public enum CombatRunMode { FullTrial, BossChallenge }

public sealed record CombatReport(
    CombatRunMode Mode,
    double ElapsedCombatSeconds,
    int HitsTaken,
    float DamageTaken,
    int PerfectBlocks,
    int PerfectDodges,
    int PostureBreaks,
    int Retries,
    IReadOnlyDictionary<string, int> HitCountByAttackName)
{
    public string Rating => CombatRating.Evaluate(this);
}

public static class CombatRating
{
    public static string Evaluate(CombatReport report)
    {
        double baseline = report.Mode == CombatRunMode.BossChallenge ? 75d : 300d;
        double timePenalty = 20d * Math.Max(0d, report.ElapsedCombatSeconds / baseline - 1d);
        double techniqueBonus = Math.Min(20d, 2d * (report.PerfectBlocks + report.PerfectDodges) + 3d * report.PostureBreaks);
        double score = 100d - timePenalty - 4d * report.HitsTaken - 0.2d * report.DamageTaken
            - 10d * report.Retries + techniqueBonus;
        return score switch
        {
            >= 90d => "S",
            >= 75d => "A",
            >= 60d => "B",
            _ => "C"
        };
    }
}

public sealed class CombatTelemetry(CombatRunMode mode)
{
    private readonly Dictionary<string, int> _hitCountByAttackName = new(StringComparer.Ordinal);
    private ulong? _startedAt;
    private ulong _elapsedMsec;
    private int _hitsTaken;
    private float _damageTaken;
    private int _perfectBlocks;
    private int _perfectDodges;
    private int _postureBreaks;
    private int _retries;

    public bool HasCombat { get; private set; }

    public void BeginCombat()
    {
        HasCombat = true;
        _startedAt ??= CombatClock.UnscaledNowMsec;
    }

    public void EndCombat()
    {
        if (_startedAt is not { } start)
            return;
        _elapsedMsec += CombatClock.UnscaledNowMsec - start;
        _startedAt = null;
    }

    public void RecordDefense(PlayerDefenseCue cue)
    {
        if (_startedAt is null)
            return;
        if (cue.Result == DefenseResult.PerfectBlocked)
            _perfectBlocks++;
        if (cue.Result == DefenseResult.PerfectDodged)
            _perfectDodges++;
        if (cue.DamageToHp > 0f)
        {
            _hitsTaken++;
            _damageTaken += cue.DamageToHp;
            _hitCountByAttackName[cue.AttackName] = _hitCountByAttackName.GetValueOrDefault(cue.AttackName) + 1;
        }
        if (cue.IsDown)
            EndCombat();
    }

    public void RecordPostureBreak()
    {
        if (_startedAt is not null)
            _postureBreaks++;
    }

    public void Retry()
    {
        EndCombat();
        _retries++;
    }

    public CombatReport Snapshot()
    {
        ulong runningMsec = _startedAt is { } start ? CombatClock.UnscaledNowMsec - start : 0;
        return new CombatReport(mode, (_elapsedMsec + runningMsec) / 1000d, _hitsTaken, _damageTaken,
            _perfectBlocks, _perfectDodges, _postureBreaks, _retries,
            new ReadOnlyDictionary<string, int>(new Dictionary<string, int>(_hitCountByAttackName, StringComparer.Ordinal)));
    }
}
