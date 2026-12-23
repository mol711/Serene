#nullable disable
using System.Globalization;

namespace Serene.Shared.Contract
{
    public enum VersionCompatibility
    {
        Same,
        MinorDiffers,
        MajorDiffers,
        Invalid
    }

    // message-contract 3.3: "major.minor". Raise minor to add fields or types, major to change or remove them.
    public static class ContractVersion
    {
        public const int Major = 1;
        public const int Minor = 11;
        public const string Current = "1.11";

        public static bool TryParse(string value, out int major, out int minor)
        {
            major = 0;
            minor = 0;
            if (string.IsNullOrEmpty(value)) return false;
            string[] parts = value.Split('.');
            return parts.Length == 2 &&
                IsPlainNumber(parts[0]) && IsPlainNumber(parts[1]) &&
                int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out major) &&
                int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out minor);
        }

        // Major differs: refuse the connection. Minor differs: keep it, skip unknown fields, answer unknown types with an error.
        public static VersionCompatibility Check(string remote)
        {
            if (!TryParse(remote, out int major, out int minor)) return VersionCompatibility.Invalid;
            if (major != Major) return VersionCompatibility.MajorDiffers;
            return minor == Minor ? VersionCompatibility.Same : VersionCompatibility.MinorDiffers;
        }

        public static bool CanConnect(string remote)
        {
            VersionCompatibility result = Check(remote);
            return result == VersionCompatibility.Same || result == VersionCompatibility.MinorDiffers;
        }

        static bool IsPlainNumber(string part)
        {
            if (part.Length == 0 || part.Length > 9) return false;
            foreach (char c in part)
            {
                if (c < '0' || c > '9') return false;
            }
            return true;
        }
    }
}
