using System.Collections.Generic;

namespace AsYouLikeIt.FileProviders
{
    public class EnvironmentContext
    {
        /// <summary>
        /// The folder every path is resolved under. Paths that resolve outside it are rejected.
        /// </summary>
        public string ContentRootPath { get; set; }

        /// <summary>
        /// Optional extra folders, such as a shared drive (\\nas\files) or a mount (/mnt/share),
        /// that callers may address with a full path. A full path is accepted only when it falls under one of
        /// these roots; every other path is resolved under <see cref="ContentRootPath"/>.
        /// Bind from configuration as a JSON array.
        /// </summary>
        public IList<string> AllowedRootPaths { get; set; } = new List<string>();

        /// <summary>
        /// No longer affects disk access: paths accept either slash and are joined with the
        /// current platform's separator. Kept for configuration compatibility.
        /// </summary>
        public bool UseForwardSlashes { get; set; }
    }
}
