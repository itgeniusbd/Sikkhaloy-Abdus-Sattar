using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Sikkhaloy.Shared.Push;

/// <summary>
/// Bangla number words for the voice notices: 1000 -> "এক হাজার", 1500 -> "এক হাজার পাঁচশো", 2000 -> "দুই হাজার".
/// Bangladeshi grouping (হাজার, লাখ, কোটি). The 0-99 words are irregular in Bangla, so they come from a table.
/// </summary>
public static class BanglaNumberWords
{
    private static readonly string[] Under100 =
    [
        "শূন্য", "এক", "দুই", "তিন", "চার", "পাঁচ", "ছয়", "সাত", "আট", "নয়",
        "দশ", "এগারো", "বারো", "তেরো", "চৌদ্দ", "পনেরো", "ষোলো", "সতেরো", "আঠারো", "উনিশ",
        "বিশ", "একুশ", "বাইশ", "তেইশ", "চব্বিশ", "পঁচিশ", "ছাব্বিশ", "সাতাশ", "আটাশ", "ঊনত্রিশ",
        "ত্রিশ", "একত্রিশ", "বত্রিশ", "তেত্রিশ", "চৌত্রিশ", "পঁয়ত্রিশ", "ছত্রিশ", "সাঁইত্রিশ", "আটত্রিশ", "ঊনচল্লিশ",
        "চল্লিশ", "একচল্লিশ", "বিয়াল্লিশ", "তেতাল্লিশ", "চুয়াল্লিশ", "পঁয়তাল্লিশ", "ছেচল্লিশ", "সাতচল্লিশ", "আটচল্লিশ", "ঊনপঞ্চাশ",
        "পঞ্চাশ", "একান্ন", "বায়ান্ন", "তিপ্পান্ন", "চুয়ান্ন", "পঞ্চান্ন", "ছাপ্পান্ন", "সাতান্ন", "আটান্ন", "ঊনষাট",
        "ষাট", "একষট্টি", "বাষট্টি", "তেষট্টি", "চৌষট্টি", "পঁয়ষট্টি", "ছেষট্টি", "সাতষট্টি", "আটষট্টি", "ঊনসত্তর",
        "সত্তর", "একাত্তর", "বাহাত্তর", "তিয়াত্তর", "চুয়াত্তর", "পঁচাত্তর", "ছিয়াত্তর", "সাতাত্তর", "আটাত্তর", "ঊনআশি",
        "আশি", "একাশি", "বিরাশি", "তিরাশি", "চুরাশি", "পঁচাশি", "ছিয়াশি", "সাতাশি", "অষ্টাশি", "ঊননব্বই",
        "নব্বই", "একানব্বই", "বিরানব্বই", "তিরানব্বই", "চুরানব্বই", "পঁচানব্বই", "ছিয়ানব্বই", "সাতানব্বই", "আটানব্বই", "নিরানব্বই"
    ];

    /// <summary>Whole number in words. Negative numbers get "মাইনাস". Above 999 crore the digits are read one by one.</summary>
    public static string ToWords(long number)
    {
        if (number < 0)
            return number == long.MinValue ? Digits(number.ToString(CultureInfo.InvariantCulture)) : "মাইনাস " + ToWords(-number);
        if (number < 100)
            return Under100[number];
        if (number >= 10_000_000_000L)
            return Digits(number.ToString(CultureInfo.InvariantCulture));
        var parts = new List<string>();
        void Add(long value, string unit)
        {
            if (value > 0)
                parts.Add(ToWords(value) + " " + unit);
        }
        Add(number / 10_000_000, "কোটি");
        number %= 10_000_000;
        Add(number / 100_000, "লাখ");
        number %= 100_000;
        Add(number / 1000, "হাজার");
        number %= 1000;
        if (number >= 100)
        {
            parts.Add(Under100[number / 100] + "শো");
            number %= 100;
        }
        if (number > 0)
            parts.Add(Under100[number]);
        return string.Join(" ", parts);
    }

    /// <summary>Digit by digit ("১০৪৫" -> "এক শূন্য চার পাঁচ") for ids, receipt numbers and phone numbers.</summary>
    public static string Digits(string digits)
    {
        var words = new List<string>();
        foreach (var ch in digits)
        {
            var d = BanglaSpeech.DigitValue(ch);
            if (d >= 0)
                words.Add(Under100[d]);
        }
        return string.Join(" ", words);
    }

    /// <summary>Amount in words with the unit: 1500 -> "এক হাজার পাঁচশো টাকা", 10.5 -> "দশ টাকা পঞ্চাশ পয়সা".</summary>
    public static string Taka(decimal amount)
    {
        var negative = amount < 0;
        amount = Math.Abs(amount);
        var whole = decimal.Truncate(amount);
        var paisa = (int)Math.Round((amount - whole) * 100m, MidpointRounding.AwayFromZero);
        if (paisa >= 100)
        {
            whole += 1;
            paisa = 0;
        }
        var text = ToWords((long)whole) + " টাকা";
        if (paisa > 0)
            text += " " + ToWords(paisa) + " পয়সা";
        return negative ? "মাইনাস " + text : text;
    }
}

/// <summary>
/// Turns a notice text into text a Bangla voice reads well. Only the spoken copy is changed, never the text shown in the app:
/// URLs, emojis and symbols go, line ends / separators (| : ; - / brackets) become short pauses (commas and দাঁড়ি), amounts and numbers become
/// words, ids / receipt / phone numbers are read digit by digit, dates and times are read as words, common abbreviations are spelled out
/// (Tk, ৳, ID, SMS, GPA ...), repeated spaces and punctuation are collapsed and the text ends with a দাঁড়ি. The words of the text are never dropped.
/// </summary>
public static class BanglaSpeech
{
    /// <summary>The longest part sent to the voice in one go (also limited by FaceVoice:MaxChars).</summary>
    public const int MaxChunk = 600;

    private static readonly string[] Months =
    [
        "জানুয়ারি", "ফেব্রুয়ারি", "মার্চ", "এপ্রিল", "মে", "জুন", "জুলাই", "আগস্ট", "সেপ্টেম্বর", "অক্টোবর", "নভেম্বর", "ডিসেম্বর"
    ];

    private const string Digit = "[0-9০-৯]";
    private const string BanglaLetter = "[\u0980-\u09FF]";

    private static readonly Regex TagRx = new("<[^>]*>", RegexOptions.Compiled);
    private static readonly Regex UrlRx = new(
        @"(?:https?://|www\.)[^\s।]*[^\s।)\]\.,;!?]|[A-Za-z0-9._%+\-]+@[A-Za-z0-9\-]+(?:\.[A-Za-z0-9\-]+)+", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex ArrowRx = new(@"[\u2190-\u21FF\u27A1\u27F0-\u27FF\u2900-\u297F\u2B05-\u2B07]", RegexOptions.Compiled);
    private static readonly Regex SymbolRx = new(
        @"[\uD83C-\uD83E][\uDC00-\uDFFF]|[\u2022\u00B7\u00A9\u00AE\u2122\u200B\uFE00-\uFE0F\u20E3\u2300-\u23FF\u2460-\u24FF\u25A0-\u27BF\u2B00-\u2BFF]", RegexOptions.Compiled);
    private static readonly Regex LineEndRx = new(@"(?<=[^\s,।.!?:;])[ \t]*(?:\r\n|\r|\n)+\s*", RegexOptions.Compiled);
    private static readonly Regex LineBreakRx = new(@"\s*[\r\n]+\s*", RegexOptions.Compiled);

    private static readonly Regex DateRx = new($@"(?<!{Digit})({Digit}{{1,2}})[/.\-]({Digit}{{1,2}})[/.\-]({Digit}{{4}})(?!{Digit})", RegexOptions.Compiled);
    private static readonly Regex TimeRx = new(
        $@"(?<!{Digit})({Digit}{{1,2}}):({Digit}{{2}})(?!{Digit}|:)(?:\s*(?<ap>(?:[AaPp]\.?[Mm]\.?|এএম|পিএম)(?![A-Za-z])))?", RegexOptions.Compiled);
    private static readonly Regex MonthDashRx = new($@"(?<={BanglaLetter})-(?={Digit})", RegexOptions.Compiled);
    private static readonly Regex QuantityRx = new($@"(?<=\s|^)[xX×]\s?(?={Digit})", RegexOptions.Compiled);
    private static readonly Regex NumberRx = new(
        $@"(?<lead>৳\s*)?(?<num>{Digit}+(?:,{Digit}{{2,3}})*(?:\.{Digit}+)?)(?<unit>\s*(?:টাকা|Tk\.?|tk\.?|TK|BDT|৳))?",
        RegexOptions.Compiled);
    private static readonly Regex IdContextRx = new(
        @"(?:আইডি|আই\s?ডি|রসিদ(?:\s*(?:নং|নম্বর))?|নং|নম্বর|নাম্বার|ইনভয়েস|ফোন|মোবাইল|কোড|\bID|\bId|\bNo|\bReceipt|\bInvoice|\bPhone|\bMobile|\bCode)\s*[:.\-]?\s*$",
        RegexOptions.Compiled);
    private static readonly Regex RollContextRx = new(@"(?:রোল|\bRoll)\s*[:.\-]?\s*$", RegexOptions.Compiled);

    private static readonly (Regex Rx, string Text)[] Abbreviations =
    [
        (new Regex(@"(?<![A-Za-z])(?:Tk|TK|tk|BDT)\.?(?![A-Za-z])", RegexOptions.Compiled), " টাকা "),
        (new Regex("৳", RegexOptions.Compiled), " টাকা "),
        (new Regex(@"(?<![A-Za-z])(?:ID|Id|id)(?![A-Za-z])", RegexOptions.Compiled), " আইডি "),
        (new Regex(@"(?<![A-Za-z])SMS(?![A-Za-z])", RegexOptions.Compiled), " এসএমএস "),
        (new Regex(@"(?<![A-Za-z])CGPA(?![A-Za-z])", RegexOptions.Compiled), " সিজিপিএ "),
        (new Regex(@"(?<![A-Za-z])GPA(?![A-Za-z])", RegexOptions.Compiled), " জিপিএ "),
        (new Regex(@"(?<![A-Za-z])OTP(?![A-Za-z])", RegexOptions.Compiled), " ওটিপি "),
        (new Regex(@"(?<![A-Za-z])PDF(?![A-Za-z])", RegexOptions.Compiled), " পিডিএফ "),
        (new Regex(@"(?<![A-Za-z])A\+(?![A-Za-z])", RegexOptions.Compiled), " এ প্লাস "),
        (new Regex(@"(?<![A-Za-z])Roll(?![A-Za-z])", RegexOptions.Compiled), " রোল "),
        (new Regex(@"(?<![A-Za-z])Receipt(?![A-Za-z])", RegexOptions.Compiled), " রসিদ "),
        (new Regex(@"(?<![A-Za-z])No\.?(?=\s)", RegexOptions.Compiled), " নম্বর "),
        (new Regex($@"(?<!{BanglaLetter})নং\.?(?!{BanglaLetter})", RegexOptions.Compiled), " নম্বর "),
        (new Regex($@"(?<!{BanglaLetter})মোছা[.ঃ]", RegexOptions.Compiled), "মোছাম্মৎ "),
        (new Regex($@"(?<!{BanglaLetter})মো[.ঃ]", RegexOptions.Compiled), "মোহাম্মদ "),
        (new Regex($@"(?<!{BanglaLetter})ডা\.", RegexOptions.Compiled), "ডাক্তার "),
        (new Regex($@"(?<!{BanglaLetter})ড\.", RegexOptions.Compiled), "ডক্টর "),
        (new Regex(@"\s*%", RegexOptions.Compiled), " শতাংশ ")
    ];

    private static readonly Regex IdColonRx = new(
        @"(?<=আইডি|নম্বর|রোল|ফোন|মোবাইল|কোড)\s*[:.\-]\s*", RegexOptions.Compiled);
    private static readonly Regex GreetingRx = new(@"(আস্?সালামু\s+আলাইকুম)[\s,।.!]*", RegexOptions.Compiled);
    private static readonly Regex BeforeAmountRx = new(
        $@"(?<={BanglaLetter}|[0-9])\s+(?=(?:আপনার\s+মোট|বর্তমান\s+বকেয়া|রসিদ\s+নম্বর)(?=[\s,।]))", RegexOptions.Compiled);

    internal static int DigitValue(char ch) =>
        ch is >= '0' and <= '9' ? ch - '0' : ch is >= '০' and <= '৯' ? ch - '০' : -1;

    private static string Ascii(string digits)
    {
        var sb = new StringBuilder(digits.Length);
        foreach (var ch in digits)
        {
            var d = DigitValue(ch);
            if (d >= 0)
                sb.Append((char)('0' + d));
            else if (ch == '.')
                sb.Append(ch);
        }
        return sb.ToString();
    }

    /// <summary>The text as the voice should read it (see the class summary). Empty text gives an empty string.</summary>
    public static string Prepare(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "";
        var result = System.Net.WebUtility.HtmlDecode(TagRx.Replace(text, " "));
        result = UrlRx.Replace(result, " ");
        result = ArrowRx.Replace(result, ", ");
        result = SymbolRx.Replace(result, " ");
        result = LineEndRx.Replace(result, "। ");
        result = LineBreakRx.Replace(result, " ");
        result = DateRx.Replace(result, m =>
        {
            if (!int.TryParse(Ascii(m.Groups[1].Value), out var day) || !int.TryParse(Ascii(m.Groups[2].Value), out var month)
                || !int.TryParse(Ascii(m.Groups[3].Value), out var year) || day is < 1 or > 31 || month is < 1 or > 12)
                return m.Value;
            return $"{BanglaNumberWords.ToWords(day)} {Months[month - 1]} {BanglaNumberWords.ToWords(year)}";
        });
        result = TimeRx.Replace(result, ReadTime);
        result = MonthDashRx.Replace(result, " ");
        result = QuantityRx.Replace(result, ", পরিমাণ ");
        var source = result;
        result = NumberRx.Replace(source, m => ReadNumber(source, m));
        foreach (var (rx, replacement) in Abbreviations)
            result = rx.Replace(result, replacement);
        return Tidy(Pauses(result));
    }

    private static string ReadTime(Match m)
    {
        if (!int.TryParse(Ascii(m.Groups[1].Value), out var hour) || !int.TryParse(Ascii(m.Groups[2].Value), out var minute) || hour > 23 || minute > 59)
            return m.Value;
        var ap = m.Groups["ap"].Success ? m.Groups["ap"].Value : "";
        var pm = ap.StartsWith('P') || ap.StartsWith('p') || ap.StartsWith("পি", StringComparison.Ordinal);
        var hour24 = ap.Length > 0 && hour is >= 1 and <= 12 ? (pm ? hour % 12 + 12 : hour % 12) : hour;
        var period = ap.Length > 0 || hour > 12 || hour == 0 ? hour24 switch
        {
            >= 4 and <= 5 => "ভোর ",
            >= 6 and <= 11 => "সকাল ",
            >= 12 and <= 14 => "দুপুর ",
            >= 15 and <= 17 => "বিকাল ",
            >= 18 and <= 19 => "সন্ধ্যা ",
            _ => "রাত "
        } : "";
        var hour12 = hour24 % 12 == 0 ? 12 : hour24 % 12;
        return period + BanglaNumberWords.ToWords(hour12) + "টা" + (minute > 0 ? " " + BanglaNumberWords.ToWords(minute) + " মিনিট" : "") + " ";
    }

    private static string ReadNumber(string whole, Match m)
    {
        var num = Ascii(m.Groups["num"].Value);
        var hasUnit = m.Groups["unit"].Success || m.Groups["lead"].Success;
        var digitsOnly = num.Replace(".", "");
        if (hasUnit && decimal.TryParse(num, NumberStyles.Number, CultureInfo.InvariantCulture, out var money) && money < 1_000_000_000_000m)
            return BanglaNumberWords.Taka(money) + " ";
        var before = whole[..m.Index];
        var afterIndex = m.Index + m.Length;
        var afterLetter = before.Length > 0 && (char.IsAsciiLetter(before[^1]) || (before[^1] == '-' && before.Length > 1 && char.IsAsciiLetter(before[^2])));
        var inBrackets = before.TrimEnd().EndsWith('[') && afterIndex < whole.Length && whole[afterIndex] == ']';
        var leadingZero = num.Length > 1 && num[0] == '0' && num[1] != '.';
        if (afterLetter || inBrackets || leadingZero || IdContextRx.IsMatch(before) || digitsOnly.Length > 11
            || (digitsOnly.Length > 3 && RollContextRx.IsMatch(before)))
            return SpokenDigits(digitsOnly) + " ";
        var dot = num.IndexOf('.');
        if (dot < 0)
            return BanglaNumberWords.ToWords(long.Parse(num, CultureInfo.InvariantCulture)) + " ";
        var integer = long.Parse(num[..dot], CultureInfo.InvariantCulture);
        return BanglaNumberWords.ToWords(integer) + " দশমিক " + BanglaNumberWords.Digits(num[(dot + 1)..]) + " ";
    }

    /// <summary>Digits one by one; long numbers (phone numbers) in groups of three with a short pause between the groups.</summary>
    private static string SpokenDigits(string digits)
    {
        if (digits.Length < 7)
            return BanglaNumberWords.Digits(digits);
        var groups = new List<string>();
        for (var i = 0; i < digits.Length; i += 3)
            groups.Add(BanglaNumberWords.Digits(digits.Substring(i, Math.Min(3, digits.Length - i))));
        return string.Join(", ", groups);
    }

    /// <summary>Separators and brackets become commas, a greeting and the key phrases get their own pause.</summary>
    private static string Pauses(string text)
    {
        text = text.Replace("খাত/মাস", "খাত ও মাস");
        text = IdColonRx.Replace(text, " ");
        text = Regex.Replace(text, @"\s*[|¦]\s*", ", ");
        text = Regex.Replace(text, @"\s*[:;]\s*", ", ");
        text = Regex.Replace(text, @"\s*[–—―]+\s*", ", ");
        text = Regex.Replace(text, @"(?<=\s|^)-+(?=\s|$)", ",");
        text = text.Replace("-", " ");
        text = Regex.Replace(text, @"\s*/\s*", ", ");
        text = Regex.Replace(text, @"\s*[()\[\]{}]\s*", ", ");
        text = Regex.Replace(text, @"\s*&\s*", " ও ");
        text = Regex.Replace(text, @"…|\.{2,}", "।");
        text = Regex.Replace(text, "[*#_~^=<>@+\\\\\"“”‘’`]", " ");
        text = GreetingRx.Replace(text, "$1। ");
        return BeforeAmountRx.Replace(text, ", ");
    }

    /// <summary>Collapses spaces and repeated punctuation, puts one space after a pause and ends the text with a দাঁড়ি.</summary>
    private static string Tidy(string text)
    {
        text = Regex.Replace(text, $@"(?<={BanglaLetter}{{3}})\.(?=\s|$)", "।");
        text = Regex.Replace(text, @"\s+", " ").Trim();
        for (var i = 0; i < 3; i++)
        {
            text = Regex.Replace(text, @"\s+([,।.!?])", "$1");
            text = Regex.Replace(text, @",(?:\s*,)+", ",");
            text = Regex.Replace(text, @",\s*([।.!?])", "$1");
            text = Regex.Replace(text, @"([।.!?])\s*,", "$1");
            text = Regex.Replace(text, @"([।.])(?:\s*[।.])+", "$1");
            text = Regex.Replace(text, @"([!?])(?:\s*[।.!?])+", "$1");
        }
        text = Regex.Replace(text, @"^[\s,।.!?]+", "");
        if (text.Length == 0)
            return "";
        text = Regex.Replace(text, @"(?<=[,।!?])(?=[^\s])", " ");
        var last = text[^1];
        if (last == ',')
            return text[..^1] + "।";
        return last is '।' or '!' or '?' or '.' ? text : text + "।";
    }

    /// <summary>
    /// Cuts a long text at sentence ends, then at commas, then at spaces, into parts of at most <paramref name="max"/> characters
    /// (never more than <see cref="MaxChunk"/>). Short sentences are packed together so the voice gets as few parts as possible.
    /// </summary>
    public static List<string> Split(string text, int max)
    {
        max = Math.Clamp(max, 20, MaxChunk);
        var parts = new List<string>();
        var current = new StringBuilder();
        void Flush()
        {
            var value = current.ToString().Trim();
            if (value.Length > 0)
                parts.Add(value);
            current.Clear();
        }
        void Add(string unit)
        {
            if (current.Length + unit.Length + 1 > max)
                Flush();
            if (current.Length > 0)
                current.Append(' ');
            current.Append(unit);
        }
        foreach (var sentence in Regex.Split(text.Trim(), @"(?<=[।.!?])\s+"))
        {
            if (sentence.Length == 0)
                continue;
            if (sentence.Length <= max)
            {
                Add(sentence);
                continue;
            }
            foreach (var clause in Regex.Split(sentence, @"(?<=,)\s+"))
            {
                if (clause.Length <= max)
                {
                    Add(clause);
                    continue;
                }
                foreach (var word in clause.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (word.Length <= max)
                    {
                        Add(word);
                        continue;
                    }
                    for (var i = 0; i < word.Length; i += max)
                    {
                        Flush();
                        current.Append(word, i, Math.Min(max, word.Length - i));
                    }
                }
            }
        }
        Flush();
        return parts;
    }
}