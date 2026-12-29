using System.Text;
using System.Text.RegularExpressions;
using OnnxSharp.Ocr.PaddleOCR;

namespace OnnxSharp.Ocr.BusinessLicense;

/// <summary>
/// 营业执照版式解析：OCR 文本行 → 字段。
/// <para>
/// 兼容新旧执照：字段标签走别名表（企业名称/字号名称、公司类型/企业类型、法定代表人/负责人/投资人/执行事务合伙人、
/// 注册资本/出资额/资金数额、成立日期/注册日期、住所/经营场所/主要经营场所、营业期限/经营期限、注册号 …），
/// 统一社会信用代码与 15 位注册号都可以缺省。
/// </para>
/// <para>依赖坐标（左右分栏、同行合并、向下找续行），不依赖固定像素位置。</para>
/// </summary>
internal static class BusinessLicenseParser
{
    private static readonly (string Key, string Label, bool PrefixOnly)[] FieldAliases =
    {
        ("UnifiedSocialCreditCode", "统一社会信用代码", false),
        ("UnifiedSocialCreditCode", "社会信用代码", false),
        ("UnifiedSocialCreditCode", "信用代码", false),
        ("RegistrationNumber", "工商注册号", false),
        ("RegistrationNumber", "注册号", false),

        ("Name", "企业名称", false),
        ("Name", "字号名称", false),
        ("Name", "商户名称", false),
        ("Name", "名称", false),

        ("Type", "合伙企业类型", false),
        ("Type", "公司类型", false),
        ("Type", "企业类型", false),
        ("Type", "类型", false),

        ("LegalRepresentative", "法定代表人姓名", false),
        ("LegalRepresentative", "法定代表人", false),
        ("LegalRepresentative", "法人代表", false),
        ("LegalRepresentative", "负责人", false),
        ("Operator", "经营者姓名", false),
        ("Operator", "经营者", false),
        ("Investor", "投资人姓名", false),
        ("Investor", "投资人", false),
        ("ExecutivePartner", "执行事务合伙人", false),
        ("ExecutivePartner", "事务合伙人", false),

        ("CompositionForm", "组成形式", false),
        ("RegisteredCapital", "注册资本", false),
        ("RegisteredCapital", "注册资金", false),
        ("RegisteredCapital", "出资额", false),
        ("RegisteredCapital", "资金数额", false),
        ("PaidInCapital", "实收资本", false),
        ("EstablishmentDate", "成立日期", false),
        ("EstablishmentDate", "成立时间", false),
        ("RegistrationDate", "注册日期", false),
        ("BusinessTerm", "营业期限", false),
        ("BusinessTerm", "经营期限", false),

        ("Address", "主要经营场所", false),
        ("Address", "企业住所", false),
        ("Address", "营业场所", false),
        ("Address", "住所", false),
        ("BusinessPremises", "经营场所", false),
        ("BusinessPremises", "经营地址", false),

        ("BusinessScope", "经营范围", false),
        // 旧版执照常把经营范围拆成两段；只允许出现在行首，避免把经营范围正文里的「一般项目：」当成新标签
        ("LicensedScope", "许可经营项目", true),
        ("LicensedScope", "许可项目", true),
        ("GeneralScope", "一般经营项目", true),
        ("GeneralScope", "一般项目", true),

        ("RegistrationAuthority", "登记机关", false),
        ("RegistrationAuthority", "登记机构", false),

        ("IssueDate", "发照日期", false),
        ("IssueDate", "核准日期", false),
    };

    private static readonly (string Key, string Label, bool PrefixOnly)[] SortedAliases =
        FieldAliases.OrderByDescending(a => a.Label.Length).ToArray();

    private static readonly string[] LegalFormKeywords =
    {
        "有限责任公司",
        "股份有限公司",
        "个人独资企业",
        "合伙企业",
        "农民专业合作社",
        "个体工商户",
    };

    private static readonly Regex CreditCodePattern = new(
        "[0-9A-Z]{18}",
        RegexOptions.CultureInvariant);

    private static readonly Regex RegistrationNumberPattern = new(
        @"(?<!\d)\d{15}(?!\d)",
        RegexOptions.CultureInvariant);

    private static readonly Regex DatePattern = new(
        @"(?<!\d)((?:19|20)\d{2})(?:年|[./-])(\d{1,2})(?:月|[./-])(\d{1,2})(?:日|E|巳)?(?!\d)",
        RegexOptions.CultureInvariant);

    private const string CreditCodeCharset = "0123456789ABCDEFGHJKLMNPQRTUWXY";
    private static readonly int[] CreditCodeWeights =
    {
        1, 3, 9, 27, 19, 26, 16, 17, 20, 29, 25, 13, 8, 24, 10, 30, 28,
    };

    private static readonly string[] ScopeKeys = { "BusinessScope", "LicensedScope", "GeneralScope" };

    private sealed class Row
    {
        public string Text = string.Empty;
        public float X;
        public float Y;
        public float Width;
        public float Height;
        public int Column;
        public List<RowHit> Hits = new();

        public float Right => X + Width;
        public float Bottom => Y + Height;
        public float CenterY => Y + Height * 0.5f;
    }

    private sealed class RowHit
    {
        public Row Row = null!;
        public string Key = string.Empty;
        public int Start;
        public int Length;
    }

    public static BusinessLicenseResult Parse(IReadOnlyList<OcrLine> lines, int imageWidth, int imageHeight)
    {
        ArgumentNullException.ThrowIfNull(lines);

        if (lines.Count == 0)
            return new BusinessLicenseResult { Lines = lines };

        float width = imageWidth > 0 ? imageWidth : lines.Max(l => l.X + l.Width);
        if (width <= 0)
            width = 1f;

        float split = FindColumnSplit(lines, width);
        List<Row>[] columns = BuildRows(lines, split);

        string? businessScope = ValueOf(columns, "BusinessScope");
        string? extraScope = CombineExtraScopes(columns, businessScope);

        return new BusinessLicenseResult
        {
            UnifiedSocialCreditCode = ExtractCreditCode(columns),
            RegistrationNumber = ExtractRegistrationNumber(columns),
            Name = ValueOf(columns, "Name"),
            Type = ExtractType(columns),
            LegalRepresentative = ValueOf(columns, "LegalRepresentative"),
            Operator = ValueOf(columns, "Operator"),
            Investor = ValueOf(columns, "Investor"),
            ExecutivePartner = ValueOf(columns, "ExecutivePartner"),
            CompositionForm = ValueOf(columns, "CompositionForm"),
            RegisteredCapital = ValueOf(columns, "RegisteredCapital"),
            PaidInCapital = ValueOf(columns, "PaidInCapital"),
            EstablishmentDate = DateOfField(columns, "EstablishmentDate"),
            RegistrationDate = DateOfField(columns, "RegistrationDate"),
            BusinessTerm = ValueOf(columns, "BusinessTerm"),
            Address = ValueOf(columns, "Address"),
            BusinessPremises = ValueOf(columns, "BusinessPremises"),
            BusinessScope = businessScope is null && extraScope is null
                ? null
                : businessScope is null
                    ? extraScope
                    : extraScope is null ? businessScope : businessScope + extraScope,
            RegistrationAuthority = ValueOf(columns, "RegistrationAuthority"),
            IssueDate = DateOfField(columns, "IssueDate") ?? LastDate(columns),
            CopyType = ExtractCopyType(columns),
            Lines = lines,
        };
    }

    // ---------------- 版面整理 ----------------

    /// <summary>
    /// 两栏版式在中间有一条竖向留白；在 [0.25W, 0.75W] 里找被文本行穿过最少的位置作为分栏线。
    /// 单栏版式找不到足够干净的留白，直接返回 <see cref="float.MaxValue"/>，所有行归到一栏。
    /// </summary>
    private static float FindColumnSplit(IReadOnlyList<OcrLine> lines, float width)
    {
        var fragments = new List<(float Left, float Right, string Text)>(lines.Count);
        foreach (OcrLine line in lines)
        {
            string compact = Compact(line.Text);
            if (compact.Length == 0 || line.Width <= 0)
                continue;

            fragments.Add((line.X, line.X + line.Width, compact));
        }

        if (fragments.Count < 6)
            return float.MaxValue;

        float minX = width * 0.25f;
        float maxX = width * 0.75f;
        float step = MathF.Max(1f, width / 400f);
        float bestX = float.MaxValue;
        int bestCross = int.MaxValue;
        int tolerance = Math.Max(2, fragments.Count / 10);

        for (float x = minX; x <= maxX; x += step)
        {
            int cross = 0;
            int left = 0;
            int right = 0;

            foreach ((float fragmentLeft, float fragmentRight, string _) in fragments)
            {
                if (fragmentLeft < x && fragmentRight > x)
                    cross++;
                if (fragmentLeft < x - 2)
                    left++;
                if (fragmentLeft > x + 2)
                    right++;
            }

            if (left < 2 || right < 2)
                continue;

            if (cross < bestCross)
            {
                bestCross = cross;
                bestX = x;
            }
        }

        if (bestCross > tolerance)
            return float.MaxValue;

        // 单栏执照里「标签列 + 值列」也可能留下一条空白带；只有右栏也出现字段标签时才算真两栏
        int rightLabels = 0;
        int leftLabels = 0;
        foreach ((float fragmentLeft, float _, string text) in fragments)
        {
            bool hasLabel = HasAnyLabel(text);
            if (!hasLabel)
                continue;

            if (fragmentLeft > bestX + 2)
                rightLabels++;
            else if (fragmentLeft < bestX - 2)
                leftLabels++;
        }

        return rightLabels > 0 && leftLabels > 0 ? bestX : float.MaxValue;
    }

    private static bool HasAnyLabel(string compact)
    {
        foreach ((string _, string label, bool prefixOnly) in FieldAliases)
        {
            if (!prefixOnly && compact.Contains(label, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    private static List<Row>[] BuildRows(IReadOnlyList<OcrLine> lines, float columnSplit)
    {
        var columns = new List<Row>[]
        {
            new(),
            new(),
        };

        var byColumn = new List<Row>[]
        {
            new(),
            new(),
        };

        foreach (OcrLine line in lines)
        {
            string compact = Compact(line.Text);
            if (compact.Length == 0)
                continue;

            var fragment = new Row
            {
                Text = compact,
                X = line.X,
                Y = line.Y,
                Width = Math.Max(1f, line.Width),
                Height = Math.Max(1f, line.Height),
                Column = line.X < columnSplit ? 0 : 1,
            };

            byColumn[fragment.Column].Add(fragment);
        }

        for (int column = 0; column < 2; column++)
        {
            List<Row> sorted = byColumn[column]
                .OrderBy(r => r.CenterY)
                .ThenBy(r => r.X)
                .ToList();

            var group = new List<Row>();
            foreach (Row fragment in sorted)
            {
                if (group.Count > 0 && !SameVisualRow(group[^1], fragment))
                {
                    columns[column].Add(MergeGroup(group, column));
                    group.Clear();
                }

                group.Add(fragment);
            }

            if (group.Count > 0)
                columns[column].Add(MergeGroup(group, column));

            foreach (Row row in columns[column])
                AssignHits(row);
        }

        return columns;
    }

    private static bool SameVisualRow(Row a, Row b)
    {
        // 同一行的碎片（名/称、类/型、住/所）高度可能差很多，但垂直重叠很大、中心几乎齐平；
        // 相邻文本行即使框有重叠（DB 外扩后常见），中心差也会接近半个行高，不能被并成一行；
        // 特别高/矮的框（水印/噪声）也不能和正文框并到一起。
        float minHeight = MathF.Min(a.Height, b.Height);
        float maxHeight = MathF.Max(a.Height, b.Height);
        if (maxHeight > 3f * minHeight)
            return false;

        float centerDelta = MathF.Abs(a.CenterY - b.CenterY);
        if (centerDelta > 0.5f * minHeight)
            return false;

        float overlap = MathF.Min(a.Bottom, b.Bottom) - MathF.Max(a.Y, b.Y);
        return overlap > 0 && overlap >= 0.6f * minHeight;
    }

    private static Row MergeGroup(List<Row> group, int column)
    {
        group.Sort((a, b) => a.X.CompareTo(b.X));

        var builder = new StringBuilder();
        float x = float.MaxValue;
        float y = float.MaxValue;
        float right = float.MinValue;
        float bottom = float.MinValue;

        foreach (Row part in group)
        {
            builder.Append(part.Text);
            x = MathF.Min(x, part.X);
            y = MathF.Min(y, part.Y);
            right = MathF.Max(right, part.Right);
            bottom = MathF.Max(bottom, part.Bottom);
        }

        return new Row
        {
            Text = builder.ToString(),
            X = x,
            Y = y,
            Width = MathF.Max(1f, right - x),
            Height = MathF.Max(1f, bottom - y),
            Column = column,
        };
    }

    /// <summary>给一行文本标出所有字段标签的位置（支持一行里并排多个标签）。</summary>
    private static void AssignHits(Row row)
    {
        row.Hits.Clear();

        // 1) 行首：精确匹配（含只允许行首的旧版分段标签），否则允许 1 个同形字误差的长标签
        int cursor = 0;
        string? startKey = null;
        int startLength = 0;

        foreach ((string key, string label, bool _) in SortedAliases)
        {
            if (row.Text.StartsWith(label, StringComparison.Ordinal))
            {
                startKey = key;
                startLength = label.Length;
                break;
            }
        }

        if (startKey is null)
        {
            int bestDistance = int.MaxValue;
            foreach ((string key, string label, bool prefixOnly) in SortedAliases)
            {
                if (prefixOnly || label.Length < 4 || row.Text.Length < label.Length)
                    continue;

                int distance = 0;
                for (int i = 0; i < label.Length; i++)
                {
                    if (row.Text[i] != label[i])
                        distance++;
                }

                if (distance <= 1 && distance < bestDistance)
                {
                    bestDistance = distance;
                    startKey = key;
                    startLength = label.Length;
                }
            }
        }

        if (startKey is not null)
        {
            row.Hits.Add(new RowHit { Row = row, Key = startKey, Start = 0, Length = startLength });
            cursor = startLength;
        }

        // 2) 行内后续标签（如「注册资本…实收资本…」并排）
        while (cursor < row.Text.Length)
        {
            bool matched = false;
            foreach ((string key, string label, bool prefixOnly) in SortedAliases)
            {
                if (prefixOnly)
                    continue;

                if (cursor + label.Length <= row.Text.Length &&
                    string.CompareOrdinal(row.Text, cursor, label, 0, label.Length) == 0)
                {
                    row.Hits.Add(new RowHit { Row = row, Key = key, Start = cursor, Length = label.Length });
                    cursor += label.Length;
                    matched = true;
                    break;
                }
            }

            if (!matched)
                cursor++;
        }
    }

    private static string Compact(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (!char.IsWhiteSpace(c))
                builder.Append(c);
        }

        return builder.ToString();
    }

    // ---------------- 字段取值 ----------------

    private static bool IsContinuationField(string key)
        => key is "Address" or "BusinessPremises" or "BusinessScope" or "BusinessTerm";

    private static List<(Row Row, RowHit Hit)> FindHits(List<Row>[] columns, string key)
    {
        var result = new List<(Row, RowHit)>();
        foreach (List<Row> rows in columns)
        {
            foreach (Row row in rows)
            {
                foreach (RowHit hit in row.Hits)
                {
                    if (hit.Key == key)
                        result.Add((row, hit));
                }
            }
        }

        return result;
    }

    private static (Row Row, RowHit Hit)? FindFirstHit(List<Row>[] columns, string key)
    {
        List<(Row Row, RowHit Hit)> hits = FindHits(columns, key);
        if (hits.Count == 0)
            return null;

        return hits.OrderBy(h => h.Row.CenterY).ThenBy(h => h.Hit.Start).First();
    }

    private static string? ValueOf(List<Row>[] columns, string key)
    {
        (Row row, RowHit hit)? found = FindFirstHit(columns, key);
        if (found is null)
            return null;

        (Row anchorRow, RowHit anchorHit) = found.Value;
        string value = SegmentValue(anchorRow, anchorHit);

        if (IsContinuationField(key))
        {
            value += CollectContinuation(columns[anchorRow.Column], anchorRow, anchorHit);
        }
        else if (value.Length == 0)
        {
            Row? next = NextRow(columns[anchorRow.Column], anchorRow);
            if (next is not null && next.Hits.Count == 0)
            {
                float centerDelta = next.CenterY - anchorRow.CenterY;
                float limit = 2.4f * MathF.Max(anchorRow.Height, next.Height);
                if (centerDelta > 0 && centerDelta <= limit)
                    value = CleanValue(next.Text, 0);
            }
        }

        return value.Length == 0 ? null : value;
    }

    private static string? CombineExtraScopes(List<Row>[] columns, string? businessScope)
    {
        string? combined = null;
        foreach (string key in new[] { "LicensedScope", "GeneralScope" })
        {
            foreach ((Row row, RowHit hit) in FindHits(columns, key).OrderBy(h => h.Row.CenterY).ThenBy(h => h.Hit.Start))
            {
                string value = SegmentValue(row, hit);
                if (value.Length == 0)
                    continue;

                // 已经作为经营范围正文续行被拼进去的，不再重复追加
                if (businessScope is not null && businessScope.Contains(value, StringComparison.Ordinal))
                    continue;

                if (combined is not null && combined.Contains(value, StringComparison.Ordinal))
                    continue;

                combined += value;
            }
        }

        return combined;
    }

    private static string SegmentValue(Row row, RowHit hit)
    {
        int end = row.Text.Length;
        foreach (RowHit other in row.Hits)
        {
            if (other.Start > hit.Start && other.Start < end)
                end = other.Start;
        }

        int i = hit.Start + hit.Length;
        while (i < end && IsLeadingSeparator(row.Text[i]))
            i++;
        return i >= end ? string.Empty : row.Text[i..end];
    }

    private static Row? NextRow(List<Row> rows, Row row)
    {
        int index = rows.IndexOf(row);
        return index >= 0 && index + 1 < rows.Count ? rows[index + 1] : null;
    }

    private static string CollectContinuation(List<Row> rows, Row anchorRow, RowHit anchorHit)
    {
        int index = rows.IndexOf(anchorRow);
        if (index < 0)
            return string.Empty;

        float hitX = anchorRow.X + anchorRow.Width *
            (anchorHit.Start / (float)Math.Max(1, anchorRow.Text.Length));
        float minX = hitX + 0.10f * anchorRow.Width;
        float maxX = anchorRow.Right + 0.05f * anchorRow.Width;

        var builder = new StringBuilder();
        Row previous = anchorRow;

        for (int i = index + 1; i < rows.Count; i++)
        {
            Row candidate = rows[i];

            // 遇到下一个字段就停；「许可项目/一般项目」属于经营范围正文，不算新字段
            if (candidate.Hits.Any(h => !ScopeKeys.Contains(h.Key)))
                break;

            float centerDelta = candidate.CenterY - previous.CenterY;
            float limit = 2.2f * previous.Height;
            if (centerDelta > limit)
                break;

            // 高度差太大的框是水印/印章/噪声，不当作正文续行
            if (candidate.Height > 3f * previous.Height)
                continue;

            // 续行必须落在标签右侧、与首行同栏，避免把页脚/水印拼进来
            if (candidate.X < minX || candidate.X > maxX)
                continue;

            builder.Append(candidate.Text);
            previous = candidate;
        }

        return builder.ToString();
    }

    private static string CleanValue(string text, int startIndex)
    {
        int i = startIndex;
        while (i < text.Length && IsLeadingSeparator(text[i]))
            i++;
        return i >= text.Length ? string.Empty : text[i..];
    }

    private static bool IsLeadingSeparator(char c)
        => char.IsWhiteSpace(c) || c is ':' or '：' or '，' or ',' or '、' or '。' or '.' or '·' or '-' or '—' or '_';

    // ---------------- 字段特化 ----------------

    private static string? ExtractType(List<Row>[] columns)
    {
        foreach ((Row row, RowHit hit) in FindHits(columns, "Type").OrderBy(h => h.Row.CenterY).ThenBy(h => h.Hit.Start))
        {
            string? fromRow = ExtractLegalForm(row.Text[hit.Start..]);
            if (fromRow is not null)
                return BalanceParentheses(fromRow);

            string segment = SegmentValue(row, hit);
            fromRow = ExtractLegalForm(segment);
            if (fromRow is not null)
                return BalanceParentheses(fromRow);
        }

        foreach (List<Row> rows in columns)
        {
            foreach (Row row in rows)
            {
                string? legalForm = ExtractLegalForm(row.Text);
                if (legalForm is not null)
                    return BalanceParentheses(legalForm);
            }
        }

        return ValueOf(columns, "Type");
    }

    private static string? ExtractLegalForm(string text)
    {
        int bestIndex = int.MaxValue;
        string? best = null;

        foreach (string keyword in LegalFormKeywords)
        {
            int index = text.IndexOf(keyword, StringComparison.Ordinal);
            if (index < 0)
                continue;

            if (index < bestIndex || (index == bestIndex && best is not null && keyword.Length > best.Length))
            {
                bestIndex = index;
                best = text[index..];
            }
        }

        return best;
    }

    private static string BalanceParentheses(string text)
    {
        int openAscii = 0, closeAscii = 0, openFull = 0, closeFull = 0;
        foreach (char c in text)
        {
            switch (c)
            {
                case '(': openAscii++; break;
                case ')': closeAscii++; break;
                case '（': openFull++; break;
                case '）': closeFull++; break;
            }
        }

        if (openAscii <= closeAscii && openFull <= closeFull)
            return text;

        var builder = new StringBuilder(text);
        while (closeAscii < openAscii)
        {
            builder.Append(')');
            closeAscii++;
        }

        while (closeFull < openFull)
        {
            builder.Append('）');
            closeFull++;
        }

        return builder.ToString();
    }

    private static string? DateOfField(List<Row>[] columns, string key)
    {
        (Row row, RowHit hit)? found = FindFirstHit(columns, key);
        if (found is null)
            return null;

        (Row anchorRow, RowHit anchorHit) = found.Value;
        string segment = SegmentValue(anchorRow, anchorHit);
        Match match = DatePattern.Match(segment);
        if (match.Success)
            return NormalizeDate(match);

        match = DatePattern.Match(anchorRow.Text[anchorHit.Start..]);
        if (match.Success)
            return NormalizeDate(match);

        Row? next = NextRow(columns[anchorRow.Column], anchorRow);
        if (next is not null && next.Hits.Count == 0)
        {
            float centerDelta = next.CenterY - anchorRow.CenterY;
            if (centerDelta > 0 && centerDelta <= 2.4f * MathF.Max(anchorRow.Height, next.Height))
            {
                match = DatePattern.Match(next.Text);
                if (match.Success)
                    return NormalizeDate(match);
            }
        }

        return segment.Length == 0 ? null : segment;
    }

    private static string? LastDate(List<Row>[] columns)
    {
        string? result = null;
        float bestY = float.MinValue;

        foreach (List<Row> rows in columns)
        {
            foreach (Row row in rows)
            {
                Match match = DatePattern.Match(row.Text);
                if (!match.Success)
                    continue;

                if (row.CenterY > bestY)
                {
                    bestY = row.CenterY;
                    result = NormalizeDate(match);
                }
            }
        }

        return result;
    }

    private static string NormalizeDate(Match match)
        => $"{match.Groups[1].Value}年{match.Groups[2].Value}月{match.Groups[3].Value}日";

    private static string? ExtractCopyType(List<Row>[] columns)
    {
        foreach (List<Row> rows in columns)
        {
            foreach (Row row in rows)
            {
                if (row.Text.Contains("副本", StringComparison.Ordinal))
                    return "副本";
                if (row.Text.Contains("正本", StringComparison.Ordinal))
                    return "正本";
            }
        }

        return null;
    }

    private static string? ExtractRegistrationNumber(List<Row>[] columns)
    {
        string? fromLabel = ValueOf(columns, "RegistrationNumber");
        if (!string.IsNullOrEmpty(fromLabel))
        {
            string digits = KeepAsciiLettersDigits(fromLabel);
            if (digits.Length >= 10)
                return digits;
        }

        foreach (List<Row> rows in columns)
        {
            foreach (Row row in rows)
            {
                Match match = RegistrationNumberPattern.Match(row.Text);
                if (match.Success)
                    return match.Value;
            }
        }

        return fromLabel;
    }

    private static string KeepAsciiLettersDigits(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (char.IsAsciiLetterOrDigit(c))
                builder.Append(c);
        }

        return builder.ToString();
    }

    private static string? ExtractCreditCode(List<Row>[] columns)
    {
        string? fallback = null;
        var candidates = new List<string>();

        foreach (List<Row> rows in columns)
        {
            foreach (Row row in rows)
            {
                string upper = row.Text.ToUpperInvariant();
                foreach (Match match in CreditCodePattern.Matches(upper))
                    candidates.Add(match.Value);

                // 代码有时会和相邻字符合并成一个长串，单独把这行的字母数字抽出来
                var alnum = new StringBuilder();
                foreach (char c in upper)
                {
                    if (char.IsAsciiLetterOrDigit(c))
                        alnum.Append(c);
                }

                if (alnum.Length >= 18 && alnum.Length <= 22)
                    candidates.Add(alnum.ToString());
            }
        }

        foreach (string candidate in candidates)
        {
            if (candidate.Length < 18)
                continue;

            string normalized = NormalizeCreditCode(candidate);
            if (IsValidCreditCode(normalized))
                return normalized;

            string? repaired = TryRepairCreditCode(candidate);
            if (repaired is not null)
                return repaired;

            fallback ??= normalized;
        }

        return fallback;
    }

    private static string NormalizeCreditCode(string code)
    {
        var chars = code.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            chars[i] = chars[i] switch
            {
                'O' => '0',
                'I' => '1',
                'L' => '1',
                'S' => '5',
                'Z' => '2',
                _ => chars[i],
            };
        }

        return new string(chars);
    }

    private static string? TryRepairCreditCode(string original)
    {
        string normalized = NormalizeCreditCode(original);
        if (IsValidCreditCode(normalized))
            return normalized;

        foreach (string variant in SingleCharVariants(normalized))
        {
            if (IsValidCreditCode(variant))
                return variant;
        }

        return null;
    }

    private static IEnumerable<string> SingleCharVariants(string code)
    {
        for (int i = 0; i < code.Length; i++)
        {
            char current = code[i];
            string replacements = current switch
            {
                '0' => "OD",
                '1' => "IL",
                '2' => "Z",
                '5' => "S",
                '8' => "B",
                '6' => "G",
                'O' => "0",
                'I' => "1",
                'L' => "1",
                'S' => "5",
                'Z' => "2",
                'B' => "8",
                'G' => "6",
                _ => string.Empty,
            };

            foreach (char replacement in replacements)
            {
                if (replacement == current)
                    continue;

                char[] chars = code.ToCharArray();
                chars[i] = replacement;
                yield return new string(chars);
            }
        }
    }

    private static bool IsValidCreditCode(string code)
    {
        if (code.Length != 18)
            return false;

        int sum = 0;
        for (int i = 0; i < 17; i++)
        {
            int value = CreditCodeCharset.IndexOf(code[i]);
            if (value < 0)
                return false;
            sum += value * CreditCodeWeights[i];
        }

        int checkIndex = (31 - sum % 31) % 31;
        return CreditCodeCharset.IndexOf(code[17]) == checkIndex;
    }
}
