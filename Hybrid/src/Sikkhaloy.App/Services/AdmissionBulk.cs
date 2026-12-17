using System.Globalization;
using System.Text;
using Sikkhaloy.Shared.Classes;
using Sikkhaloy.Shared.Students;

namespace Sikkhaloy.App.Services;

public enum BulkField
{
    StudentCode, StudentsName, FathersName, SMSPhoneNo, ClassName, Session, RollNo, Section, Group, Shift,
    Gender, DateofBirth, Religion, BloodGroup, LegalIdentity, Email, PermanentAddress, LocalAddress,
    FatherOccupation, FatherPhone, MothersName, MotherOccupation, MotherPhone,
    GuardianName, GuardianRelation, GuardianPhone, PrevSchool, PrevClass, PrevExamYear, PrevExamGrade, OtherDetails
}

public enum BulkRowResult { None, Saved, Synced, Pending, Failed }

/// <summary>One Excel column. MaxLength is the dbo.Student / dbo.StudentsClass column size (13 for the parent phones = the
/// single-admission form's maxlength), 0 = value is matched against a list instead.</summary>
public sealed record BulkColumn(BulkField Field, string Key, bool Required, int MaxLength, string SampleA, string SampleB);

public sealed class BulkAdmissionRow
{
    public int RowNumber { get; init; }
    /// <summary>Built exactly like the single-admission form builds its model before SyncEngine.SaveStudentAsync.</summary>
    public StudentDto Student { get; } = new() { Gender = "Male", Religion = "Islam" };
    public int YearId { get; set; }
    public string YearName { get; set; } = "";
    public bool DuplicateInFile { get; set; }
    public List<string> Errors { get; } = [];
    public bool IsValid => Errors.Count == 0;
    public BulkRowResult Result { get; set; }
    public string? ResultNote { get; set; }
}

public sealed class AdmissionBulkContext
{
    public IReadOnlyList<SchoolClassDto> Classes { get; init; } = [];
    public ClassStructureDto Structure { get; init; } = new();
    public IReadOnlyList<EducationYearDto> Years { get; init; } = [];
    public int DefaultYearId { get; init; }
    public int DefaultClassId { get; init; }
    public int DefaultSectionId { get; init; }
    public int DefaultGroupId { get; init; }
    public int DefaultShiftId { get; init; }
}

public sealed class AdmissionBulkParseResult
{
    public List<BulkAdmissionRow> Rows { get; } = [];
    public int SkippedSamples { get; set; }
    public string? Error { get; set; }
}

/// <summary>
/// Excel bulk admission: sample workbook + row parser. Every row is turned into the same StudentDto the single
/// admission form produces (same defaults: Gender "Male", Religion "Islam", Status "Active", blank optional text = null,
/// Section/Group/Shift null when not chosen), and is then saved through the same SyncEngine.SaveStudentAsync + sync push,
/// so dbo.Student / dbo.Student_Image / dbo.StudentsClass get exactly what a single admission writes.
/// </summary>
public static class AdmissionBulk
{
    public const string DataSheetName = "Students";
    public const string ListSheetName = "Lists";
    public const string SamplePrefix = "SAMPLE-";
    public const int TemplateRows = 2000;

    public static readonly string[] Genders = ["Male", "Female"];
    public static readonly string[] Religions = ["Islam", "Hinduism", "Buddhism", "Christianity"];
    public static readonly string[] BloodGroups = ["Unknown", "A+", "A-", "B+", "B-", "AB+", "AB-", "O+", "O-"];

    public static readonly IReadOnlyList<BulkColumn> Columns =
    [
        new(BulkField.StudentCode, "abulk.col.id", true, 50, "SAMPLE-1", "SAMPLE-2"),
        new(BulkField.StudentsName, "abulk.col.name", true, 50, "Abdullah Al Mamun", "Fatema Akter"),
        new(BulkField.FathersName, "abulk.col.father", true, 50, "Abdur Rahim", "Abdul Karim"),
        new(BulkField.SMSPhoneNo, "abulk.col.mobile", true, 11, "01712345678", "01812345678"),
        new(BulkField.ClassName, "abulk.col.class", true, 0, "", ""),
        new(BulkField.Session, "abulk.col.session", false, 0, "", ""),
        new(BulkField.RollNo, "abulk.col.roll", false, 100, "1", "2"),
        new(BulkField.Section, "abulk.col.section", false, 0, "", ""),
        new(BulkField.Group, "abulk.col.group", false, 0, "", ""),
        new(BulkField.Shift, "abulk.col.shift", false, 0, "", ""),
        new(BulkField.Gender, "abulk.col.gender", false, 0, "Male", "Female"),
        new(BulkField.DateofBirth, "abulk.col.dob", false, 0, "15/01/2014", "20/06/2013"),
        new(BulkField.Religion, "abulk.col.religion", false, 0, "Islam", "Islam"),
        new(BulkField.BloodGroup, "abulk.col.blood", false, 0, "B+", ""),
        new(BulkField.LegalIdentity, "abulk.col.legal", false, 50, "20141234567890123", ""),
        new(BulkField.Email, "abulk.col.email", false, 50, "", ""),
        new(BulkField.PermanentAddress, "abulk.col.permAddr", false, 1000, "Madan, Netrokona", "Madan, Netrokona"),
        new(BulkField.LocalAddress, "abulk.col.localAddr", false, 1000, "Madan, Netrokona", ""),
        new(BulkField.FatherOccupation, "abulk.col.fatherJob", false, 50, "Farmer", "Teacher"),
        new(BulkField.FatherPhone, "abulk.col.fatherPhone", false, 13, "01712345678", ""),
        new(BulkField.MothersName, "abulk.col.mother", false, 50, "Rahima Begum", "Amena Khatun"),
        new(BulkField.MotherOccupation, "abulk.col.motherJob", false, 50, "Housewife", ""),
        new(BulkField.MotherPhone, "abulk.col.motherPhone", false, 13, "", ""),
        new(BulkField.GuardianName, "abulk.col.guardian", false, 500, "", ""),
        new(BulkField.GuardianRelation, "abulk.col.relation", false, 50, "", ""),
        new(BulkField.GuardianPhone, "abulk.col.guardianPhone", false, 13, "", ""),
        new(BulkField.PrevSchool, "abulk.col.prevSchool", false, 128, "", ""),
        new(BulkField.PrevClass, "abulk.col.prevClass", false, 50, "", ""),
        new(BulkField.PrevExamYear, "abulk.col.prevYear", false, 50, "", ""),
        new(BulkField.PrevExamGrade, "abulk.col.prevGrade", false, 50, "", ""),
        new(BulkField.OtherDetails, "abulk.col.other", false, 2000, "", "")
    ];

    private static readonly Dictionary<string, string> GenderWords = Words(
        ("Male", ["male", "m", "boy", "ছেলে", "ছাত্র", "পুরুষ", "বালক"]),
        ("Female", ["female", "f", "girl", "মেয়ে", "মেয়ে", "ছাত্রী", "মহিলা", "বালিকা", "নারী"]));

    private static readonly Dictionary<string, string> ReligionWords = Words(
        ("Islam", ["islam", "muslim", "ইসলাম", "মুসলিম", "মুসলমান"]),
        ("Hinduism", ["hinduism", "hindu", "হিন্দু", "সনাতন"]),
        ("Buddhism", ["buddhism", "buddhist", "বৌদ্ধ"]),
        ("Christianity", ["christianity", "christian", "খ্রিস্টান", "খ্রিষ্টান", "খৃষ্টান"]));

    // ------------------------------------------------------------------ sample workbook

    public static byte[] BuildTemplate(AdmissionBulkContext ctx, AppLocale locale, string schoolName)
    {
        var classNames = ctx.Classes.Select(c => c.Name).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct().ToList();
        var yearNames = ctx.Years.Select(YearName).Where(n => n.Length > 0).Distinct().ToList();
        var defaultYear = ctx.Years.FirstOrDefault(y => y.EducationYearID == ctx.DefaultYearId);
        var sampleClass = ctx.Classes.FirstOrDefault(c => c.ClassID == ctx.DefaultClassId) ?? ctx.Classes.FirstOrDefault();
        var sampleParts = sampleClass is null ? ([], [], []) : ctx.Structure.AssignedParts(sampleClass.ClassID);

        // Sheet 1: data entry
        var data = new SimpleXlsx.Sheet { Name = DataSheetName, ColumnStyle = SimpleXlsx.Text, FreezeRows = 1, Selected = true };
        data.Add(Columns.Select(c => (Header(c, locale), c.Required ? SimpleXlsx.HeadRequired : SimpleXlsx.HeadOptional)).ToArray());
        foreach (var second in new[] { false, true })
        {
            data.Add(Columns.Select(c => (c.Field switch
            {
                BulkField.ClassName => sampleClass?.Name ?? "",
                BulkField.Session => defaultYear is null ? "" : YearName(defaultYear),
                BulkField.Section => sampleParts.Sections.FirstOrDefault(x => x.ServerId > 0)?.Name ?? "",
                BulkField.Group => sampleParts.Groups.FirstOrDefault(x => x.ServerId > 0)?.Name ?? "",
                BulkField.Shift => sampleParts.Shifts.FirstOrDefault(x => x.ServerId > 0)?.Name ?? "",
                _ => second ? c.SampleB : c.SampleA
            }, SimpleXlsx.Example)).ToArray());
        }
        foreach (var c in Columns)
            data.Widths.Add(Math.Clamp(Header(c, locale).Length + 4, 16, 34));

        var lists = new SimpleXlsx.Sheet { Name = ListSheetName, ColumnStyle = SimpleXlsx.Text };
        var listColumns = new List<(BulkField Field, List<string> Values)>
        {
            (BulkField.ClassName, classNames),
            (BulkField.Session, yearNames),
            (BulkField.Gender, Genders.ToList()),
            (BulkField.Religion, Religions.ToList()),
            (BulkField.BloodGroup, BloodGroups.ToList())
        };
        lists.Add(listColumns.Select(l => (locale.T(Columns.First(c => c.Field == l.Field).Key), SimpleXlsx.HeadOptional)).ToArray());
        var maxList = listColumns.Max(l => l.Values.Count);
        for (var i = 0; i < maxList; i++)
            lists.Add(listColumns.Select(l => (i < l.Values.Count ? l.Values[i] : "", SimpleXlsx.Normal)).ToArray());
        for (var i = 0; i < listColumns.Count; i++)
        {
            lists.Widths.Add(24);
            var count = listColumns[i].Values.Count;
            if (count == 0)
                continue;
            var dataCol = Columns.ToList().FindIndex(c => c.Field == listColumns[i].Field);
            var letter = SimpleXlsx.ColumnName(i);
            data.Lists.Add((dataCol, 2, TemplateRows, $"{ListSheetName}!${letter}$2:${letter}${count + 1}"));
        }

        // Sheet 2: instructions + the institution's real classes / sections / groups / shifts
        var help = new SimpleXlsx.Sheet { Name = locale.IsBengali ? "Instructions" : "Instructions" };
        help.Widths.AddRange([30, 70, 30, 30]);
        help.Add((locale.T("abulk.x.title"), SimpleXlsx.Title));
        if (!string.IsNullOrWhiteSpace(schoolName))
            help.Add((schoolName, SimpleXlsx.Bold));
        help.Blank();
        help.Add((locale.T("abulk.x.rules"), SimpleXlsx.Bold));
        for (var i = 1; i <= 9; i++)
            help.Add(($"{i}.", SimpleXlsx.Normal), (locale.T($"abulk.rule{i}", SamplePrefix, DataSheetName), SimpleXlsx.Wrap));
        help.Blank();
        help.Add((locale.T("abulk.x.legend"), SimpleXlsx.Bold));
        help.Add(($"[{locale.T("abulk.req")}]", SimpleXlsx.HeadRequired), (locale.T("abulk.x.legendReq"), SimpleXlsx.Wrap));
        help.Add(($"[{locale.T("abulk.opt")}]", SimpleXlsx.HeadOptional), (locale.T("abulk.x.legendOpt"), SimpleXlsx.Wrap));
        help.Add((SamplePrefix + "1", SimpleXlsx.Example), (locale.T("abulk.x.legendSample", SamplePrefix), SimpleXlsx.Wrap));
        help.Blank();
        help.Add((locale.T("abulk.x.columns"), SimpleXlsx.Bold));
        foreach (var c in Columns)
            help.Add((Header(c, locale), c.Required ? SimpleXlsx.HeadRequired : SimpleXlsx.HeadOptional), (ColumnHelp(c, locale, ctx), SimpleXlsx.Wrap));
        help.Blank();
        help.Add((locale.T("abulk.x.classes"), SimpleXlsx.Bold));
        help.Add((locale.T("abulk.col.class"), SimpleXlsx.HeadOptional), (locale.T("abulk.col.section"), SimpleXlsx.HeadOptional),
            (locale.T("abulk.col.group"), SimpleXlsx.HeadOptional), (locale.T("abulk.col.shift"), SimpleXlsx.HeadOptional));
        foreach (var c in ctx.Classes)
        {
            var parts = ctx.Structure.AssignedParts(c.ClassID);
            help.Add((c.Name, SimpleXlsx.Wrap),
                (JoinNames(parts.Sections, locale), SimpleXlsx.Wrap),
                (JoinNames(parts.Groups, locale), SimpleXlsx.Wrap),
                (JoinNames(parts.Shifts, locale), SimpleXlsx.Wrap));
        }
        if (ctx.Classes.Count == 0)
            help.Add((locale.T("edit.noClasses"), SimpleXlsx.Note));
        help.Blank();
        help.Add((locale.T("abulk.x.sessions"), SimpleXlsx.Bold));
        foreach (var y in ctx.Years)
            help.Add((YearName(y), SimpleXlsx.Wrap), (y.EducationYearID == ctx.DefaultYearId ? locale.T("abulk.x.default") : "", SimpleXlsx.Note));
        help.Blank();
        help.Add((locale.T("abulk.x.values"), SimpleXlsx.Bold));
        help.Add((locale.T("abulk.col.gender"), SimpleXlsx.Wrap), (locale.T("abulk.x.genderVals"), SimpleXlsx.Wrap));
        help.Add((locale.T("abulk.col.religion"), SimpleXlsx.Wrap), (locale.T("abulk.x.religionVals"), SimpleXlsx.Wrap));
        help.Add((locale.T("abulk.col.blood"), SimpleXlsx.Wrap), (string.Join(", ", BloodGroups), SimpleXlsx.Wrap));
        help.Add((locale.T("abulk.col.dob"), SimpleXlsx.Wrap), (locale.T("abulk.x.dateVals"), SimpleXlsx.Wrap));
        help.Add((locale.T("abulk.col.mobile"), SimpleXlsx.Wrap), (locale.T("abulk.x.mobileVals"), SimpleXlsx.Wrap));

        return SimpleXlsx.Write([data, help, lists]);
    }

    private static string JoinNames(List<ClassPartDto> parts, AppLocale locale)
    {
        var names = parts.Where(x => x.ServerId > 0).Select(x => x.Name).ToList();
        return names.Count == 0 ? locale.T("abulk.x.none") : string.Join(", ", names);
    }

    private static string ColumnHelp(BulkColumn c, AppLocale locale, AdmissionBulkContext ctx)
    {
        var kind = locale.T(c.Required ? "abulk.req" : "abulk.opt");
        var text = c.Field switch
        {
            BulkField.StudentCode => locale.T("abulk.d.id"),
            BulkField.SMSPhoneNo => locale.T("abulk.d.mobile"),
            BulkField.ClassName => locale.T("abulk.d.class"),
            BulkField.Session => locale.T("abulk.d.session"),
            BulkField.Section or BulkField.Group or BulkField.Shift => locale.T("abulk.d.part"),
            BulkField.Gender => locale.T("abulk.d.gender"),
            BulkField.DateofBirth => locale.T("abulk.d.dob"),
            BulkField.Religion => locale.T("abulk.d.religion"),
            BulkField.BloodGroup => locale.T("abulk.d.blood"),
            BulkField.FatherPhone or BulkField.MotherPhone or BulkField.GuardianPhone => locale.T("abulk.d.phone"),
            _ => c.MaxLength > 0 ? locale.T("abulk.d.text", c.MaxLength) : ""
        };
        return text.Length == 0 ? kind : $"{kind}. {text}";
    }

    public static string Header(BulkColumn c, AppLocale locale) =>
        $"{locale.T(c.Key)} [{locale.T(c.Required ? "abulk.req" : "abulk.opt")}]";

    public static string YearName(EducationYearDto y) =>
        string.IsNullOrWhiteSpace(y.Name) ? y.EducationYearID.ToString(CultureInfo.InvariantCulture) : y.Name.Trim();

    // ------------------------------------------------------------------ parser

    public static AdmissionBulkParseResult Parse(IReadOnlyList<(int Row, string[] Cells)> sheet, AdmissionBulkContext ctx, AppLocale locale)
    {
        var result = new AdmissionBulkParseResult();
        var headerMap = HeaderMap();
        var headerIndex = -1;
        var cols = new Dictionary<BulkField, int>();
        for (var i = 0; i < Math.Min(sheet.Count, 15); i++)
        {
            var found = new Dictionary<BulkField, int>();
            var cells = sheet[i].Cells;
            for (var c = 0; c < cells.Length; c++)
            {
                if (headerMap.TryGetValue(Norm(cells[c]), out var f) && !found.ContainsKey(f))
                    found[f] = c;
            }
            if (found.Count >= 3)
            {
                headerIndex = i;
                cols = found;
                break;
            }
        }

        if (headerIndex < 0)
        {
            result.Error = locale.T("abulk.err.noHeader");
            return result;
        }

        var missing = Columns
            .Where(c => c.Required && !cols.ContainsKey(c.Field) && !(c.Field == BulkField.ClassName && ctx.DefaultClassId > 0))
            .Select(c => locale.T(c.Key))
            .ToList();
        if (missing.Count > 0)
        {
            result.Error = locale.T("abulk.err.missingCols", string.Join(", ", missing));
            return result;
        }

        var firstRowByCode = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = headerIndex + 1; i < sheet.Count; i++)
        {
            var (rowNo, cells) = sheet[i];
            string Get(BulkField f) => cols.TryGetValue(f, out var c) && c < cells.Length ? Clean(cells[c]) : "";
            if (cols.Keys.All(f => Get(f).Length == 0))
                continue;

            var code = RemoveSpaces(Get(BulkField.StudentCode));
            if (code.StartsWith(SamplePrefix, StringComparison.OrdinalIgnoreCase))
            {
                result.SkippedSamples++;
                continue;
            }

            var row = new BulkAdmissionRow { RowNumber = rowNo };
            Fill(row, Get, code, ctx, locale);
            if (code.Length > 0)
            {
                if (firstRowByCode.TryGetValue(code, out var first))
                {
                    row.DuplicateInFile = true;
                    row.Errors.Add(locale.T("abulk.err.dupFile", first));
                }
                else
                {
                    firstRowByCode[code] = rowNo;
                }
            }
            result.Rows.Add(row);
        }

        return result;
    }

    private static void Fill(BulkAdmissionRow row, Func<BulkField, string> get, string code, AdmissionBulkContext ctx, AppLocale locale)
    {
        var s = row.Student;
        string Label(BulkField f) => locale.T(Columns.First(c => c.Field == f).Key);
        void Need(BulkField f) => row.Errors.Add(locale.T("abulk.err.need", Label(f)));
        string? Text(BulkField f)
        {
            var v = get(f);
            if (v.Length == 0)
                return null;
            var max = Columns.First(c => c.Field == f).MaxLength;
            if (max > 0 && v.Length > max)
                row.Errors.Add(locale.T("abulk.err.tooLong", Label(f), max));
            return v;
        }

        // Required student information (same checks as the single form's SaveAsync)
        if (code.Length == 0)
            Need(BulkField.StudentCode);
        else if (code.Length > 50)
            row.Errors.Add(locale.T("abulk.err.tooLong", Label(BulkField.StudentCode), 50));
        s.StudentCode = code;

        var name = Text(BulkField.StudentsName);
        if (name is null)
            Need(BulkField.StudentsName);
        s.StudentsName = name ?? "";

        var father = Text(BulkField.FathersName);
        if (father is null)
            Need(BulkField.FathersName);
        s.FathersName = father;

        var mobileRaw = get(BulkField.SMSPhoneNo);
        var mobile = NormalizeMobile(mobileRaw);
        if (mobileRaw.Length == 0)
            Need(BulkField.SMSPhoneNo);
        else if (!IsBdMobile(mobile))
            row.Errors.Add(locale.T("abulk.err.mobile", mobileRaw));
        s.SMSPhoneNo = mobile;

        // Session
        var yearText = get(BulkField.Session);
        if (yearText.Length == 0)
        {
            row.YearId = ctx.DefaultYearId;
        }
        else
        {
            var year = ctx.Years.FirstOrDefault(y => Same(YearName(y), yearText));
            if (year is null)
                row.Errors.Add(locale.T("abulk.err.session", yearText, string.Join(", ", ctx.Years.Select(YearName))));
            else
                row.YearId = year.EducationYearID;
        }
        if (row.YearId <= 0 && yearText.Length == 0)
            row.Errors.Add(locale.T("abulk.err.need", Label(BulkField.Session)));
        row.YearName = ctx.Years.FirstOrDefault(y => y.EducationYearID == row.YearId) is { } yy ? YearName(yy) : (row.YearId > 0 ? row.YearId.ToString(CultureInfo.InvariantCulture) : "");

        // Class + Section / Group / Shift (only the parts assigned to that class, like the form's drop-downs)
        var classText = get(BulkField.ClassName);
        SchoolClassDto? cls = null;
        if (classText.Length == 0)
        {
            cls = ctx.Classes.FirstOrDefault(c => c.ClassID == ctx.DefaultClassId && c.ClassID > 0);
            if (cls is null)
                Need(BulkField.ClassName);
        }
        else
        {
            cls = ctx.Classes.FirstOrDefault(c => c.ClassID > 0 && Same(c.Name, classText));
            if (cls is null)
                row.Errors.Add(locale.T("abulk.err.class", classText));
        }

        if (cls is not null)
        {
            s.ClassID = cls.ClassID;
            s.ClassName = cls.Name;
            var parts = ctx.Structure.AssignedParts(cls.ClassID);
            var useDefaults = cls.ClassID == ctx.DefaultClassId;
            (s.SectionID, s.SectionName) = Part(get(BulkField.Section), parts.Sections, useDefaults ? ctx.DefaultSectionId : 0, BulkField.Section);
            (s.SubjectGroupID, s.GroupName) = Part(get(BulkField.Group), parts.Groups, useDefaults ? ctx.DefaultGroupId : 0, BulkField.Group);
            (s.ShiftID, s.ShiftName) = Part(get(BulkField.Shift), parts.Shifts, useDefaults ? ctx.DefaultShiftId : 0, BulkField.Shift);
        }

        (int?, string?) Part(string text, List<ClassPartDto> all, int defaultId, BulkField field)
        {
            var list = all.Where(x => x.ServerId > 0).ToList();
            if (text.Length == 0)
            {
                var d = defaultId > 0 ? list.FirstOrDefault(x => x.ServerId == defaultId) : null;
                return d is null ? (null, null) : (d.ServerId, d.Name);
            }
            if (list.Count == 0)
            {
                row.Errors.Add(locale.T("abulk.err.noPart", Label(field), cls?.Name ?? ""));
                return (null, null);
            }
            var hit = list.FirstOrDefault(x => Same(x.Name, text));
            if (hit is null)
            {
                row.Errors.Add(locale.T("abulk.err.badPart", Label(field), text, string.Join(", ", list.Select(x => x.Name))));
                return (null, null);
            }
            return (hit.ServerId, hit.Name);
        }

        s.RollNo = Text(BulkField.RollNo);

        // Gender / religion: the form always sends one (defaults Male / Islam)
        var gender = get(BulkField.Gender);
        if (gender.Length > 0)
        {
            if (GenderWords.TryGetValue(Key(gender), out var g))
                s.Gender = g;
            else
                row.Errors.Add(locale.T("abulk.err.gender", gender));
        }

        var religion = get(BulkField.Religion);
        if (religion.Length > 0)
        {
            if (ReligionWords.TryGetValue(Key(religion), out var r))
                s.Religion = r;
            else
                row.Errors.Add(locale.T("abulk.err.religion", religion));
        }

        var blood = get(BulkField.BloodGroup);
        if (blood.Length > 0)
        {
            var b = NormalizeBlood(blood);
            if (b is null)
                row.Errors.Add(locale.T("abulk.err.blood", blood));
            s.BloodGroup = b;
        }

        var dob = get(BulkField.DateofBirth);
        if (dob.Length > 0)
        {
            if (TryDate(dob, out var date) && date.Year >= 1900 && date.Date <= DateTime.Today)
                s.DateofBirth = date.Date;
            else
                row.Errors.Add(locale.T("abulk.err.dob", dob));
        }

        var email = Text(BulkField.Email);
        if (email is not null && (email.Contains(' ') || email.IndexOf('@') < 1 || email.LastIndexOf('.') < email.IndexOf('@')))
            row.Errors.Add(locale.T("abulk.err.email", email));
        s.StudentEmailAddress = email;

        s.LegalIdentity = Text(BulkField.LegalIdentity);
        s.StudentPermanentAddress = Text(BulkField.PermanentAddress);
        s.StudentsLocalAddress = Text(BulkField.LocalAddress);
        s.FatherOccupation = Text(BulkField.FatherOccupation);
        s.FatherPhoneNumber = Phone(BulkField.FatherPhone);
        s.MothersName = Text(BulkField.MothersName);
        s.MotherOccupation = Text(BulkField.MotherOccupation);
        s.MotherPhoneNumber = Phone(BulkField.MotherPhone);
        s.GuardianName = Text(BulkField.GuardianName);
        s.GuardianRelationshipwithStudent = Text(BulkField.GuardianRelation);
        s.GuardianPhoneNumber = Phone(BulkField.GuardianPhone);
        s.PrevSchoolName = Text(BulkField.PrevSchool);
        s.PrevClass = Text(BulkField.PrevClass);
        s.PrevExamYear = Text(BulkField.PrevExamYear);
        s.PrevExamGrade = Text(BulkField.PrevExamGrade);
        s.OtherDetails = Text(BulkField.OtherDetails);
        s.Status = "Active";

        string? Phone(BulkField f)
        {
            var v = get(f);
            if (v.Length == 0)
                return null;
            var digits = AsciiDigits(v);
            // Excel drops the leading 0 of a number typed into a General cell: 1712345678 -> 01712345678
            if (digits.Length == 10 && digits[0] == '1' && digits.All(char.IsDigit))
                v = "0" + digits;
            if (v.Length > 13)
                row.Errors.Add(locale.T("abulk.err.tooLong", Label(f), 13));
            return v;
        }
    }

    // ------------------------------------------------------------------ helpers

    private static Dictionary<string, BulkField> HeaderMap()
    {
        var map = new Dictionary<string, BulkField>(StringComparer.Ordinal);
        foreach (var c in Columns)
        {
            foreach (var lang in new[] { "en", "bn" })
            {
                var key = Norm(AppStrings.Get(lang, c.Key));
                if (key.Length > 0)
                    map.TryAdd(key, c.Field);
            }
            map.TryAdd(Norm(c.Field.ToString()), c.Field);
        }
        return map;
    }

    /// <summary>Header text without the [Required]/[Optional] marker, '*', spaces and punctuation, lower case.</summary>
    private static string Norm(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "";
        var t = text.Normalize(NormalizationForm.FormC);
        var sb = new StringBuilder(t.Length);
        var depth = 0;
        foreach (var ch in t)
        {
            if (ch is '[' or '(')
            {
                depth++;
                continue;
            }
            if (ch is ']' or ')')
            {
                depth = Math.Max(0, depth - 1);
                continue;
            }
            if (depth > 0)
                continue;
            var cat = char.GetUnicodeCategory(ch);
            if (char.IsLetterOrDigit(ch) || cat is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark)
                sb.Append(char.ToLowerInvariant(ch));
        }
        return sb.ToString();
    }

    private static string Key(string text) =>
        new string(text.Normalize(NormalizationForm.FormC).Trim().ToLowerInvariant().Where(ch => !char.IsWhiteSpace(ch) && ch != '.').ToArray());

    private static Dictionary<string, string> Words(params (string Value, string[] Words)[] groups)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (value, words) in groups)
            foreach (var w in words)
                map.TryAdd(Key(w), value);
        return map;
    }

    private static bool Same(string? a, string? b) =>
        string.Equals(Collapse(a), Collapse(b), StringComparison.OrdinalIgnoreCase);

    private static string Collapse(string? text) =>
        string.Join(' ', AsciiDigits((text ?? "").Normalize(NormalizationForm.FormC)).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string Clean(string? cell) => (cell ?? "").Replace('\u00A0', ' ').Trim();

    private static string RemoveSpaces(string text) => new(text.Where(ch => !char.IsWhiteSpace(ch)).ToArray());

    /// <summary>Bangla digits (০-৯) to ASCII.</summary>
    public static string AsciiDigits(string text)
    {
        var chars = text.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (chars[i] is >= '\u09E6' and <= '\u09EF')
                chars[i] = (char)('0' + (chars[i] - '\u09E6'));
        }
        return new string(chars);
    }

    /// <summary>Same rule as the form (digits only, 8801.. -> 01..), plus the zero Excel drops from 1XXXXXXXXX.</summary>
    public static string NormalizeMobile(string raw)
    {
        var digits = new string(AsciiDigits(raw ?? "").Where(char.IsDigit).ToArray());
        if (digits.StartsWith("880", StringComparison.Ordinal) && digits.Length >= 13)
            digits = digits[2..];
        if (digits.Length == 10 && digits[0] == '1')
            digits = "0" + digits;
        return digits;
    }

    public static bool IsBdMobile(string? digits) =>
        digits is { Length: 11 } && digits.StartsWith("01", StringComparison.Ordinal) && digits[2] is >= '3' and <= '9';

    private static string? NormalizeBlood(string raw)
    {
        var t = raw.ToUpperInvariant().Replace(" ", "").Replace("(", "").Replace(")", "");
        if (t.EndsWith("VE", StringComparison.Ordinal))
            t = t[..^2];
        if (t is "UNKNOWN")
            return "Unknown";
        return BloodGroups.FirstOrDefault(b => b == t);
    }

    private static readonly string[] DateFormats =
    [
        "dd/MM/yyyy", "d/M/yyyy", "dd-MM-yyyy", "d-M-yyyy", "dd.MM.yyyy", "d.M.yyyy",
        "yyyy-MM-dd", "yyyy/MM/dd", "yyyy-M-d", "yyyy/M/d",
        "dd/MM/yyyy HH:mm:ss", "d/M/yyyy H:mm:ss", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss",
        "d MMM yyyy", "dd MMM yyyy", "d-MMM-yyyy", "dd-MMM-yyyy", "d MMMM yyyy", "dd MMMM yyyy"
    ];

    public static bool TryDate(string raw, out DateTime date)
    {
        var t = AsciiDigits(raw).Trim();
        if (!t.Contains('/') && !t.Contains('-') && !t.Contains('.') && !t.Contains(' ')
            && double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var serial)
            && serial is > 1 and < 80000)
        {
            date = DateTime.FromOADate(serial).Date;
            return true;
        }
        return DateTime.TryParseExact(t, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out date);
    }
}