namespace ChatGptToPdf.API.Services.Helpers
{
    /// <summary>
    /// Design tokens for the conversation document. The palette classes express the same two
    /// provider themes (ChatGPT, Gemini) that the export format was designed with.
    /// </summary>
    public class MarkdownTheme
    {
        public string TextPrimary { get; set; } = "#09090B";
        public string TextSecondary { get; set; } = "#27272A";
        public string TextMuted { get; set; } = "#71717A";
        public string BorderLight { get; set; } = "#E4E4E7";
        public string BorderSubtle { get; set; } = "#F4F4F5";
        public string PrimaryDark { get; set; } = "#0E8A6C";
        public string AccentPrimary { get; set; } = "#10A37F";
        public string PrimaryLight { get; set; } = "#F0FDF4";
        public string QuoteBg { get; set; } = "#F0FDF4";
        public string CodeDarkBg { get; set; } = "#18181B";
        public string CodeHeaderBg { get; set; } = "#27272A";
        public string CodeTextColor { get; set; } = "#F4F4F5";
        public string InlineCodeBg { get; set; } = "#F4F4F5";
        public string InlineCodeText { get; set; } = "#09090B";

        // Code block chrome + syntax highlighting
        public string CodeBorder { get; set; } = "#3F3F46";
        public string CodeLineNumber { get; set; } = "#6E6E76";
        public string CodeKeyword { get; set; } = "#7DD3FC";
        public string CodeString { get; set; } = "#86EFAC";
        public string CodeNumber { get; set; } = "#FCD34D";
        public string CodeComment { get; set; } = "#8B8B93";

        // Table styling
        public string TableHeaderBg { get; set; } = "#ECFDF5";
        public string TableHeaderText { get; set; } = "#065F46";
        public string TableHeaderRule { get; set; } = "#A7F3D0";
        public string TableStripe { get; set; } = "#FAFAFA";
        public string TableRule { get; set; } = "#D4D4D8";

        public static readonly MarkdownTheme ChatGPT = new();
        public static readonly MarkdownTheme Gemini = new()
        {
            TextPrimary = "#202124",
            TextSecondary = "#3C4043",
            TextMuted = "#5F6368",
            BorderLight = "#DADCE0",
            BorderSubtle = "#F1F3F4",
            PrimaryDark = "#1557B0",
            AccentPrimary = "#1A73E8",
            PrimaryLight = "#EEF4FF",
            QuoteBg = "#EEF4FF",
            CodeDarkBg = "#1E293B",
            CodeHeaderBg = "#0F172A",
            CodeTextColor = "#F8FAFC",
            InlineCodeBg = "#F1F5F9",
            InlineCodeText = "#202124",
            CodeBorder = "#334155",
            CodeLineNumber = "#64748B",
            TableHeaderBg = "#EEF4FF",
            TableHeaderText = "#1557B0",
            TableHeaderRule = "#BBDEFB",
            TableStripe = "#F8FAFC",
            TableRule = "#DADCE0"
        };
    }
}
