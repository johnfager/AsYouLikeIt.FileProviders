
namespace AsYouLikeIt.FileProviders
{
    public class StorageAccountConfig
    {
        /// <summary>
        /// Optional full Azure Storage connection string. When set, it is used as is and
        /// <see cref="StorageAccountName"/>, <see cref="AccessKey"/> and <see cref="EndpointSuffix"/> are ignored.
        /// Use "UseDevelopmentStorage=true" for the Azurite emulator.
        /// </summary>
        public string ConnectionString { get; set; }

        public string StorageAccountName { get; set; }

        public string AccessKey { get; set; }

        public bool UseLowerCase { get; set; }

        public string EndpointSuffix { get; set; }
    }
}
