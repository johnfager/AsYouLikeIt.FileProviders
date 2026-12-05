using System;
using System.Collections.Generic;
using System.IO;

namespace AsYouLikeIt.FileProviders.Services
{
    /// <summary>
    /// Maps common file extensions to MIME types, so uploaded blobs are served with the right Content-Type.
    /// </summary>
    public static class ContentTypes
    {
        public const string Default = "application/octet-stream";

        private static readonly Dictionary<string, string> Map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [".txt"] = "text/plain; charset=utf-8",
            [".csv"] = "text/csv; charset=utf-8",
            [".tsv"] = "text/tab-separated-values; charset=utf-8",
            [".htm"] = "text/html; charset=utf-8",
            [".html"] = "text/html; charset=utf-8",
            [".css"] = "text/css; charset=utf-8",
            [".js"] = "text/javascript; charset=utf-8",
            [".md"] = "text/markdown; charset=utf-8",
            [".json"] = "application/json",
            [".xml"] = "application/xml",
            [".pdf"] = "application/pdf",
            [".zip"] = "application/zip",
            [".gz"] = "application/gzip",
            [".png"] = "image/png",
            [".jpg"] = "image/jpeg",
            [".jpeg"] = "image/jpeg",
            [".gif"] = "image/gif",
            [".webp"] = "image/webp",
            [".svg"] = "image/svg+xml",
            [".ico"] = "image/x-icon",
            [".mp4"] = "video/mp4",
            [".mp3"] = "audio/mpeg",
            [".wav"] = "audio/wav",
            [".doc"] = "application/msword",
            [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            [".xls"] = "application/vnd.ms-excel",
            [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            [".ppt"] = "application/vnd.ms-powerpoint",
            [".pptx"] = "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        };

        /// <summary>
        /// Returns the MIME type for a file name or path, or <see cref="Default"/> when the extension is unknown.
        /// </summary>
        public static string FromFileName(string fileName)
        {
            if (string.IsNullOrEmpty(fileName))
            {
                return Default;
            }
            var extension = Path.GetExtension(fileName);
            return !string.IsNullOrEmpty(extension) && Map.TryGetValue(extension, out var contentType) ? contentType : Default;
        }
    }
}
