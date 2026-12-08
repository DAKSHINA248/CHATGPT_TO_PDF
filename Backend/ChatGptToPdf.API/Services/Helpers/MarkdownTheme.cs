namespace ChatGptToPdf.API.Services.Helpers
{
    /// <summary>
    /// Design tokens for the conversation document. One palette per provider (ChatGPT, Gemini,
    /// Grok) so the printed document keeps the product's identity while sharing the same
    /// layout, typography and print rules. Each palette carries three accents: the primary is
    /// used for fills and rules, the secondary and tertiary only for the gradient signature
    /// strip, so body text always keeps its contrast on paper.
    /// </summary>
    public class MarkdownTheme
    {
        public string TextPrimary { get; set; } = "#101012";
        public string TextSecondary { get; set; } = "#2B2B31";
        public string TextMuted { get; set; } = "#73737E";
        public string BorderLight { get; set; } = "#E7E3D6";
        public string BorderSubtle { get; set; } = "#F8F6EF";
        public string PrimaryDark { get; set; } = "#3F5B12";
        public string AccentPrimary { get; set; } = "#C8F24B";
        public string AccentSecondary { get; set; } = "#B9A2FF";
        public string AccentTertiary { get; set; } = "#FF8FB1";
        public string PrimaryLight { get; set; } = "#F4F8E3";
        public string QuoteBg { get; set; } = "#F7F9EF";
        public string CodeDarkBg { get; set; } = "#15161A";
        public string CodeHeaderBg { get; set; } = "#1F2129";
        public string CodeTextColor { get; set; } = "#F4F3EE";
        public string InlineCodeBg { get; set; } = "#F1EEE3";
        public string InlineCodeText { get; set; } = "#26260F";

        // Code block chrome + syntax highlighting
        public string CodeBorder { get; set; } = "#2E3038";
        public string CodeLineNumber { get; set; } = "#6F717C";
        public string CodeKeyword { get; set; } = "#C4B5FD";
        public string CodeString { get; set; } = "#D7F27C";
        public string CodeNumber { get; set; } = "#FFB3C7";
        public string CodeComment { get; set; } = "#8B8D98";

        // Table styling
        public string TableHeaderBg { get; set; } = "#F2F7DC";
        public string TableHeaderText { get; set; } = "#33420B";
        public string TableHeaderRule { get; set; } = "#DFE9B4";
        public string TableStripe { get; set; } = "#FBFAF4";
        public string TableRule { get; set; } = "#E4E5D6";

        public static readonly MarkdownTheme ChatGPT = new();

        /// <summary>Gemini prints in lilac with a sky-blue counter-accent.</summary>
        public static readonly MarkdownTheme Gemini = new()
        {
            TextPrimary = "#15121F",
            TextSecondary = "#302B40",
            TextMuted = "#726C86",
            BorderLight = "#E6E2F2",
            BorderSubtle = "#F8F6FF",
            PrimaryDark = "#4C1D95",
            AccentPrimary = "#B9A2FF",
            AccentSecondary = "#8BE9FD",
            AccentTertiary = "#FF9EC4",
            PrimaryLight = "#F4F0FF",
            QuoteBg = "#F6F2FF",
            CodeDarkBg = "#16131F",
            CodeHeaderBg = "#221C33",
            CodeTextColor = "#F5F3FF",
            InlineCodeBg = "#F2EEFF",
            InlineCodeText = "#2B2140",
            CodeBorder = "#352C4A",
            CodeLineNumber = "#7B7191",
            CodeKeyword = "#C7B7FF",
            CodeString = "#A7F3D0",
            CodeNumber = "#FDE68A",
            CodeComment = "#8F88A3",
            TableHeaderBg = "#F3EEFF",
            TableHeaderText = "#4C1D95",
            TableHeaderRule = "#DED1FF",
            TableStripe = "#FBFAFF",
            TableRule = "#E5E0F0"
        };

        /// <summary>Grok prints with an electric pink accent on a near-black monochrome base.</summary>
        public static readonly MarkdownTheme Grok = new()
        {
            TextPrimary = "#121215",
            TextSecondary = "#2B2B31",
            TextMuted = "#73737E",
            BorderLight = "#EBE3E6",
            BorderSubtle = "#FBF6F8",
            PrimaryDark = "#B01A55",
            AccentPrimary = "#FF8FB1",
            AccentSecondary = "#D9F45B",
            AccentTertiary = "#B9A2FF",
            PrimaryLight = "#FFF0F5",
            QuoteBg = "#FFF4F8",
            CodeDarkBg = "#141416",
            CodeHeaderBg = "#1F1F23",
            CodeTextColor = "#F7F7F8",
            InlineCodeBg = "#F6EFF2",
            InlineCodeText = "#2A2126",
            CodeBorder = "#33333A",
            CodeLineNumber = "#74747E",
            CodeKeyword = "#F0ABFC",
            CodeString = "#D9F45B",
            CodeNumber = "#FDBA74",
            CodeComment = "#8B8B93",
            TableHeaderBg = "#FFF0F5",
            TableHeaderText = "#9D174D",
            TableHeaderRule = "#FFD3E3",
            TableStripe = "#FCFAFB",
            TableRule = "#ECE3E7"
        };
    }
}
