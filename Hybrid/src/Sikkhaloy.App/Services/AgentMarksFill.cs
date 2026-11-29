using Sikkhaloy.Shared.Agent;
using Sikkhaloy.Shared.Exam;

namespace Sikkhaloy.App.Services;

/// <summary>
/// Visual mode helper shared by /exam/input and /teacher/marks: writes one student's marks from an assistant step into
/// the page's own sheet rows (the same objects the inputs are bound to), exactly as typing would.
/// </summary>
public static class AgentMarksFill
{
    public static AgentStepResult Apply(InputSheetDto sheet, bool allSubs, AgentPageStep step, AppLocale locale)
    {
        var student = sheet.Students.FirstOrDefault(x => x.StudentClassID == step.Id);
        if (student is null)
            return AgentStepResult.Skip(locale.T("ai.drive.noRow", string.IsNullOrWhiteSpace(step.Value) ? step.Id.ToString() : step.Value));
        if (step.Field == "subs" && !allSubs)
            return AgentStepResult.Stop(locale.T("ai.drive.noOption", locale.T("tch.subExam")));

        if (!allSubs)
        {
            var c = step.Cells.FirstOrDefault();
            if (c is null)
                return AgentStepResult.Done;
            student.Absent = c.Absent;
            student.MarksObtained = c.Absent ? null : c.Marks;
            return AgentStepResult.Done;
        }

        var missing = 0;
        foreach (var c in step.Cells)
        {
            var sub = student.Subs.FirstOrDefault(x => x.SubExamID == c.SubExamId);
            if (sub is null)
            {
                missing++;
                continue;
            }
            sub.Absent = c.Absent;
            sub.MarksObtained = c.Absent ? null : c.Marks;
        }
        return missing == 0
            ? AgentStepResult.Done
            : AgentStepResult.Skip(locale.T("ai.drive.noRow", (string.IsNullOrWhiteSpace(step.Value) ? step.Id.ToString() : step.Value) + " (" + locale.T("tch.subExam") + ")"));
    }

    /// <summary>Checks a select option exists in the page's own list before setting it.</summary>
    public static bool Has(IEnumerable<ExamOptionDto> options, int id) => options.Any(x => x.Id == id);
}
