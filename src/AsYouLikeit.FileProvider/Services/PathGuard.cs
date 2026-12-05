using AsYouLikeIt.Sdk.Common.Exceptions;
using System;

namespace AsYouLikeIt.FileProviders.Services
{
    /// <summary>
    /// Input checks shared by the file services, so that every provider rejects the same unsafe paths.
    /// </summary>
    internal static class PathGuard
    {
        private static readonly char[] Separators = { '/', '\\' };

        /// <summary>
        /// Throws when <paramref name="path"/> is null, contains a NUL character, or has a "." or ".." segment.
        /// Paths are always relative to the provider's root, so a parent-directory segment is never needed
        /// and is the usual way to escape the root.
        /// </summary>
        public static void ValidatePath(string path, string paramName)
        {
            if (path == null)
            {
                throw new ArgumentNullException(paramName);
            }

            if (path.IndexOf('\0') >= 0)
            {
                throw new FriendlyArgumentException(paramName, $"{paramName} '{path.Replace('\0', '?')}' contains a NUL character.");
            }

            foreach (var segment in path.Split(Separators))
            {
                var trimmed = segment.Trim();
                if (trimmed == "." || trimmed == "..")
                {
                    throw new FriendlyArgumentException(paramName, $"{paramName} '{path}' must not contain '.' or '..' segments.");
                }
            }
        }

        public static void ValidateBufferSize(int bufferSize, string paramName, int max)
        {
            if (bufferSize <= 0 || bufferSize > max)
            {
                throw new ArgumentOutOfRangeException(paramName, bufferSize, $"{paramName} must be between 1 and {max} bytes.");
            }
        }

        public static void ValidateReadableStream(System.IO.Stream stream, string paramName)
        {
            if (stream == null)
            {
                throw new ArgumentNullException(paramName);
            }
            if (!stream.CanRead)
            {
                throw new ArgumentException($"{paramName} must be readable.", paramName);
            }
        }
    }
}
