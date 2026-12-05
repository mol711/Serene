namespace Serene.Characters
{
    // Validates character model IDs used in CharacterRoster and character.modelId (lowercase ASCII letters, digits, hyphens).
    public static class CharacterModelId
    {
        public static bool IsValid(string modelId)
        {
            if (string.IsNullOrEmpty(modelId)) return false;

            int length = modelId.Length;
            for (int i = 0; i < length; i++)
            {
                char c = modelId[i];
                bool isLower = c >= 'a' && c <= 'z';
                bool isDigit = c >= '0' && c <= '9';
                bool isHyphen = c == '-';
                if (!isLower && !isDigit && !isHyphen) return false;
                if (isHyphen && (i == 0 || i == length - 1)) return false;
            }
            return true;
        }
    }
}
