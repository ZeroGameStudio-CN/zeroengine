namespace ZeroEngine.Core.Content
{
    public static class StableContentIdPolicy
    {
        public static bool IsValid(string value)
        {
            if (string.IsNullOrEmpty(value)
                || !IsLowerAlphaNumeric(value[0])
                || !IsLowerAlphaNumeric(value[value.Length - 1]))
            {
                return false;
            }

            for (var i = 1; i < value.Length - 1; i++)
            {
                var character = value[i];
                if (!IsLowerAlphaNumeric(character)
                    && character != '.'
                    && character != '_'
                    && character != '-')
                {
                    return false;
                }
            }

            return true;
        }

        public static bool IsValidOptional(string value)
        {
            return string.IsNullOrEmpty(value) || IsValid(value);
        }

        private static bool IsLowerAlphaNumeric(char character)
        {
            return character >= 'a' && character <= 'z'
                   || character >= '0' && character <= '9';
        }
    }
}
