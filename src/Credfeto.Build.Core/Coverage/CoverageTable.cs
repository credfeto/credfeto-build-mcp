using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Credfeto.Build.Core.Coverage;

// The table of one language's COVERAGE.md section. The percentage stays the second column, where the coverage ratchet
// reads the Overall figure; the covered and coverable line counts it came from follow it
public static class CoverageTable
{
    public static string Render(CoverageLanguage language, IReadOnlyList<CoverageRow> rows, CoverageRow overall)
    {
        StringBuilder builder = new();
        builder
            .Append("## ")
            .Append(language.Heading)
            .Append("\n\n| ")
            .Append(language.ComponentColumn)
            .Append(" | Line Coverage | Covered | Coverable |\n")
            .Append("| --- | --- | --- | --- |\n");

        foreach (CoverageRow row in rows)
        {
            AppendRow(builder: builder, row: row, bold: false);
        }

        AppendRow(builder: builder, row: overall with { Name = language.OverallLabel }, bold: true);

        return builder.ToString();
    }

    private static void AppendRow(StringBuilder builder, CoverageRow row, bool bold)
    {
        string emphasis = bold ? "**" : string.Empty;

        builder.Append("| ").Append(emphasis).Append(row.Name).Append(emphasis);
        AppendCell(builder: builder, value: row.Percentage, emphasis: emphasis);
        AppendCell(builder: builder, value: Format(row.Covered), emphasis: emphasis);
        AppendCell(builder: builder, value: Format(row.Coverable), emphasis: emphasis);
        builder.Append(" |\n");
    }

    private static void AppendCell(StringBuilder builder, string value, string emphasis)
    {
        builder.Append(" | ").Append(emphasis).Append(value).Append(emphasis);
    }

    private static string Format(int count)
    {
        return count.ToString(provider: CultureInfo.InvariantCulture);
    }
}
