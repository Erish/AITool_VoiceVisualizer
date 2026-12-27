namespace AITool.VoiceVisualizer.Core;

/// <summary>
/// Result of comparing the live voice against the loaded reference file:
/// how close it is, and concrete articulation advice for getting closer.
/// Medians over voiced frames are used so a few bad frames cannot skew it.
/// </summary>
public sealed class ComparisonReport
{
    /// <summary>0..100 closeness score, or null when comparison was impossible.</summary>
    public double? Score { get; init; }
    public double? ReferencePitchHz { get; init; }
    public double? LivePitchHz { get; init; }
    /// <summary>Live minus reference pitch, in semitones.</summary>
    public double? PitchSemitoneDifference { get; init; }
    /// <summary>Median F1..F4 of the reference (null entries when unknown).</summary>
    public IReadOnlyList<double?> ReferenceFormants { get; init; } = Array.Empty<double?>();
    public IReadOnlyList<double?> LiveFormants { get; init; } = Array.Empty<double?>();
    public int ReferenceVoicedFrames { get; init; }
    public int LiveVoicedFrames { get; init; }
    /// <summary>One-line summary, e.g. for the log panel header.</summary>
    public string Summary { get; init; } = "";
    /// <summary>Advice lines, most important first.</summary>
    public IReadOnlyList<string> Advice { get; init; } = Array.Empty<string>();
    /// <summary>Stable key describing the advice direction, for de-duplicating log output.</summary>
    public string Signature { get; init; } = "";
}

public static class VoiceComparison
{
    /// <summary>Minimum voiced frames on each side for a meaningful comparison.</summary>
    public const int MinimumVoicedFrames = 8;

    public static ComparisonReport Compare(
        IReadOnlyList<AnalysisFrame> reference,
        IReadOnlyList<AnalysisFrame> live)
    {
        Stats refStats = Stats.From(reference);
        Stats liveStats = Stats.From(live);

        if (refStats.VoicedFrames < MinimumVoicedFrames)
        {
            return new ComparisonReport
            {
                ReferenceVoicedFrames = refStats.VoicedFrames,
                LiveVoicedFrames = liveStats.VoicedFrames,
                Summary = "比較できません",
                Advice = new[]
                {
                    "ファイル側の有声区間が少なすぎます。声が入っている音声ファイルを読み込むか、" +
                    "再生位置を声の区間に合わせてください。",
                },
                Signature = "no-reference",
            };
        }
        if (liveStats.VoicedFrames < MinimumVoicedFrames)
        {
            return new ComparisonReport
            {
                ReferencePitchHz = refStats.PitchHz,
                ReferenceFormants = refStats.Formants,
                ReferenceVoicedFrames = refStats.VoicedFrames,
                LiveVoicedFrames = liveStats.VoicedFrames,
                Summary = "比較できません",
                Advice = new[]
                {
                    "ライブ入力の声がまだ十分に取れていません。入力を開始して、" +
                    "母音を1〜2秒伸ばして発声してみてください。",
                },
                Signature = "no-live",
            };
        }

        var advice = new List<string>();
        double penalty = 0;
        var signature = new List<string>();

        // ---- Pitch ----
        double semitones = 12 * Math.Log2(liveStats.PitchHz!.Value / refStats.PitchHz!.Value);
        penalty += Math.Min(40, Math.Abs(semitones) * 9);
        string pitchText =
            $"ピッチ: ライブ {liveStats.PitchHz:F0} Hz / ファイル {refStats.PitchHz:F0} Hz" +
            $"（{semitones:+0.0;-0.0;0.0}半音）";
        if (Math.Abs(semitones) < 0.5)
        {
            advice.Add($"{pitchText} → ほぼ合っています。この高さを保ってください。");
            signature.Add("pitch-ok");
        }
        else if (semitones < 0)
        {
            string amount = Math.Abs(semitones) >= 3 ? "かなり" : Math.Abs(semitones) >= 1.5 ? "" : "少し";
            advice.Add($"{pitchText} → {amount}高く発声してください。" +
                       "顎を少し上げ、息のスピードを上げるイメージです。");
            signature.Add("pitch-up");
        }
        else
        {
            string amount = semitones >= 3 ? "かなり" : semitones >= 1.5 ? "" : "少し";
            advice.Add($"{pitchText} → {amount}低く発声してください。" +
                       "喉の力を抜き、胸に響かせるイメージです。");
            signature.Add("pitch-down");
        }

        // ---- F1: mouth opening / tongue height ----
        penalty += FormantPenalty(refStats.Formants[0], liveStats.Formants[0], weight: 26);
        if (refStats.Formants[0] is double refF1 && liveStats.Formants[0] is double liveF1)
        {
            double ratio = liveF1 / refF1;
            string text = $"F1: ライブ {liveF1:F0} Hz / ファイル {refF1:F0} Hz";
            if (ratio < 0.85)
            {
                advice.Add($"{text} → 口をもう少し開け、舌と顎を下げてください。" +
                           "「あ」に近い開いた母音の響きに寄ります。");
                signature.Add("f1-up");
            }
            else if (ratio > 1.18)
            {
                advice.Add($"{text} → 口の開きを少し小さくし、舌を上げてください。" +
                           "「い」「う」に近い閉じた母音の響きに寄ります。");
                signature.Add("f1-down");
            }
            else
            {
                advice.Add($"{text} → 口の開き具合は合っています。");
                signature.Add("f1-ok");
            }
        }

        // ---- F2: tongue front/back + lip rounding ----
        penalty += FormantPenalty(refStats.Formants[1], liveStats.Formants[1], weight: 26);
        if (refStats.Formants[1] is double refF2 && liveStats.Formants[1] is double liveF2)
        {
            double ratio = liveF2 / refF2;
            string text = $"F2: ライブ {liveF2:F0} Hz / ファイル {refF2:F0} Hz";
            if (ratio < 0.85)
            {
                advice.Add($"{text} → 舌を前に出し、唇の丸みを弱めてください。" +
                           "明るく前寄りの響き（「い」「え」方向）になります。");
                signature.Add("f2-up");
            }
            else if (ratio > 1.18)
            {
                advice.Add($"{text} → 舌を奥に引き、唇を丸めてください。" +
                           "暗く後ろ寄りの響き（「う」「お」方向）になります。");
                signature.Add("f2-down");
            }
            else
            {
                advice.Add($"{text} → 舌の前後の位置は合っています。");
                signature.Add("f2-ok");
            }
        }

        // ---- F3: brightness / lip rounding (secondary cue) ----
        penalty += FormantPenalty(refStats.Formants[2], liveStats.Formants[2], weight: 10);
        if (refStats.Formants[2] is double refF3 && liveStats.Formants[2] is double liveF3)
        {
            double ratio = liveF3 / refF3;
            if (ratio > 1.2)
            {
                advice.Add($"F3: ライブ {liveF3:F0} Hz / ファイル {refF3:F0} Hz → " +
                           "声が明るめです。唇を少し丸めると暗く落ち着いた響きに寄ります。");
                signature.Add("f3-down");
            }
            else if (ratio < 0.83)
            {
                advice.Add($"F3: ライブ {liveF3:F0} Hz / ファイル {refF3:F0} Hz → " +
                           "声が暗めです。唇を横に引いて前歯を見せるイメージで明るくしてください。");
                signature.Add("f3-up");
            }
        }

        // ---- Pitch stability ----
        if (liveStats.PitchSpreadSemitones > 1.0 &&
            liveStats.PitchSpreadSemitones > refStats.PitchSpreadSemitones + 0.5)
        {
            advice.Add($"ピッチの揺れがファイルより大きいです" +
                       $"（ライブ ±{liveStats.PitchSpreadSemitones:F1}半音 / " +
                       $"ファイル ±{refStats.PitchSpreadSemitones:F1}半音）→ " +
                       "息を一定に保ち、母音を伸ばして安定させてください。");
            signature.Add("unstable");
            penalty += 5;
        }

        // ---- Voiced continuity ----
        if (liveStats.TotalFrames >= 50 && liveStats.VoicedRatio < 0.4)
        {
            advice.Add("声が途切れがちです。息を止めずに長く伸ばして発声すると比較しやすくなります。");
            signature.Add("choppy");
        }

        // ---- Level (with the recording-level caveat) ----
        double levelDifference = liveStats.MedianRmsDb - refStats.MedianRmsDb;
        if (Math.Abs(levelDifference) > 12)
        {
            advice.Add(levelDifference < 0
                ? "入力レベルがファイルよりかなり小さいです。声量を上げるか、マイクに近づいてください" +
                  "（録音レベルの差の可能性もあります）。"
                : "入力レベルがファイルよりかなり大きいです。声量を抑えるか、マイクから離れてください" +
                  "（録音レベルの差の可能性もあります）。");
            signature.Add("level");
        }

        double score = Math.Clamp(100 - penalty, 0, 100);
        string verdict = score >= 85 ? "かなり近いです"
            : score >= 65 ? "近づいてきています"
            : score >= 40 ? "まだ差があります"
            : "かなり差があります";

        return new ComparisonReport
        {
            Score = score,
            ReferencePitchHz = refStats.PitchHz,
            LivePitchHz = liveStats.PitchHz,
            PitchSemitoneDifference = semitones,
            ReferenceFormants = refStats.Formants,
            LiveFormants = liveStats.Formants,
            ReferenceVoicedFrames = refStats.VoicedFrames,
            LiveVoicedFrames = liveStats.VoicedFrames,
            Summary = $"近さ {score:F0}/100（{verdict}）",
            Advice = advice,
            Signature = string.Join("|", signature) + $"|{score / 10:F0}",
        };
    }

    private static double FormantPenalty(double? reference, double? live, double weight)
    {
        if (reference is not double refValue || live is not double liveValue ||
            refValue <= 0 || liveValue <= 0)
            return 0;
        // Log-ratio distance: a 15% miss costs about half the weight.
        double distance = Math.Abs(Math.Log(liveValue / refValue)) / Math.Log(1.15);
        return Math.Min(weight, distance * weight * 0.5);
    }

    private sealed class Stats
    {
        public int TotalFrames;
        public int VoicedFrames;
        public double? PitchHz;
        public double PitchSpreadSemitones;
        public double?[] Formants = new double?[4];
        public double MedianRmsDb = -120;
        public double VoicedRatio => TotalFrames == 0 ? 0 : (double)VoicedFrames / TotalFrames;

        public static Stats From(IReadOnlyList<AnalysisFrame> frames)
        {
            var stats = new Stats { TotalFrames = frames.Count };
            var pitches = new List<double>();
            var formantValues = new List<double>[4];
            for (int i = 0; i < 4; i++) formantValues[i] = new List<double>();
            var levels = new List<double>();

            foreach (AnalysisFrame frame in frames)
            {
                if (frame.PitchHz is not double pitch) continue;
                stats.VoicedFrames++;
                pitches.Add(pitch);
                levels.Add(frame.RmsDb);
                for (int i = 0; i < 4 && i < frame.Formants.Count; i++)
                {
                    double frequency = frame.Formants[i].FrequencyHz;
                    // Plausible ranges per formant, to reject LPC outliers.
                    bool plausible = i switch
                    {
                        0 => frequency is >= 150 and <= 1300,
                        1 => frequency is >= 500 and <= 3800,
                        2 => frequency is >= 1200 and <= 4500,
                        _ => frequency is >= 2000 and <= 6000,
                    };
                    if (plausible) formantValues[i].Add(frequency);
                }
            }

            if (pitches.Count > 0)
            {
                stats.PitchHz = Median(pitches);
                double median = stats.PitchHz.Value;
                var deviations = pitches
                    .Select(p => Math.Abs(12 * Math.Log2(p / median)))
                    .ToList();
                stats.PitchSpreadSemitones = Median(deviations);
                stats.MedianRmsDb = Median(levels);
            }
            for (int i = 0; i < 4; i++)
            {
                if (formantValues[i].Count >= 3)
                    stats.Formants[i] = Median(formantValues[i]);
            }
            return stats;
        }

        private static double Median(List<double> values)
        {
            values.Sort();
            int middle = values.Count / 2;
            return values.Count % 2 == 1
                ? values[middle]
                : (values[middle - 1] + values[middle]) / 2;
        }
    }
}
