using NtfyDesktop.Localization;

namespace NtfyDesktop.Domain;

public enum Priority
{
    Min = 1,
    Low = 2,
    Default = 3,
    High = 4,
    Urgent = 5
}

public static class PriorityExtensions
{
    extension(Priority p)
    {
        public string Label => p switch
        {
            Priority.Min => Strings.Get("Priority_Min"),
            Priority.Low => Strings.Get("Priority_Low"),
            Priority.Default => Strings.Get("Priority_Default"),
            Priority.High => Strings.Get("Priority_High"),
            Priority.Urgent => Strings.Get("Priority_Urgent"),
            _ => p.ToString()
        };
    }
}
