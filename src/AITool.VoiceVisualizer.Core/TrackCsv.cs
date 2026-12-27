using System.Globalization;
using System.Text;

namespace AITool.VoiceVisualizer.Core;

/// <summary>Exports an analysis track as CSV for use in other tools.</summary>
public static class TrackCsv
{
    public static string ToCsv(IEnumerable<AnalysisFrame> frames)
    {
        var builder = new StringBuilder();
        builder.AppendLine("time_s,pitch_hz,pitch_clarity,f1_hz,f2_hz,f3_hz,f4_hz,rms_db");
        foreach (AnalysisFrame frame in frames)
        {
            builder.Append(Format(frame.TimeSeconds, "F3")).Append(',');
            builder.Append(frame.PitchHz is double pitch ? Format(pitch, "F1") : "").Append(',');
            builder.Append(Format(frame.PitchClarity, "F3"));
            for (int i = 0; i < 4; i++)
            {
                builder.Append(',');
                if (i < frame.Formants.Count)
                    builder.Append(Format(frame.Formants[i].FrequencyHz, "F0"));
            }
            builder.Append(',').Append(Format(frame.RmsDb, "F1")).AppendLine();
        }
        return builder.ToString();
    }

    private static string Format(double value, string format) =>
        value.ToString(format, CultureInfo.InvariantCulture);
}
