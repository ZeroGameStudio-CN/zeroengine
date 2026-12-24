namespace ZeroEngine.UI
{
    /// <summary>Localized presentation data. Game rules and the source of the text remain in the host.</summary>
    public readonly struct DescriptionContent
    {
        public string Title { get; }
        public string Summary { get; }
        public string Details { get; }
        public string DetailsSeparator { get; }
        public bool HasDetails => !string.IsNullOrWhiteSpace(Details);

        public DescriptionContent(string title, string summary, string details = null)
            : this(title, summary, details, "\n\n")
        {
        }

        public DescriptionContent(string title, string summary, string details, string detailsSeparator)
        {
            Title = title ?? string.Empty;
            Summary = summary ?? string.Empty;
            Details = details;
            DetailsSeparator = detailsSeparator ?? "\n\n";
        }

        public string Body(bool expanded)
        {
            if (!expanded || !HasDetails) return Summary ?? string.Empty;
            return string.IsNullOrEmpty(Summary)
                ? Details
                : Summary + (DetailsSeparator ?? "\n\n") + Details;
        }
    }
}

