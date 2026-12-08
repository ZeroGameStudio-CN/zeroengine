namespace ZeroEngine.UI
{
    /// <summary>Localized presentation data. Game rules and the source of the text remain in the host.</summary>
    public readonly struct DescriptionContent
    {
        public string Title { get; }
        public string Summary { get; }
        public string Details { get; }
        public bool HasDetails => !string.IsNullOrWhiteSpace(Details);

        public DescriptionContent(string title, string summary, string details = null)
        {
            Title = title ?? string.Empty;
            Summary = summary ?? string.Empty;
            Details = details;
        }

        public string Body(bool expanded)
        {
            if (!expanded || !HasDetails) return Summary ?? string.Empty;
            return string.IsNullOrEmpty(Summary) ? Details : Summary + "\n\n" + Details;
        }
    }
}

