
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

        /// <summary>
        /// The storage account name. With <see cref="AccessKey"/> it signs requests with the account key;
        /// without one, requests use a Microsoft Entra ID token (managed identity or developer sign-in).
        /// </summary>
        public string StorageAccountName { get; set; }

        /// <summary>
        /// Optional account key. Leave it empty in Azure to use managed identity instead, so no secret is stored.
        /// </summary>
        public string AccessKey { get; set; }

        /// <summary>
        /// Optional blob endpoint, such as "https://myaccount.blob.core.windows.net". Defaults to one built from
        /// <see cref="StorageAccountName"/> and <see cref="EndpointSuffix"/>.
        /// </summary>
        public string ServiceUri { get; set; }

        /// <summary>
        /// Optional client ID of a user-assigned managed identity. Leave empty for a system-assigned identity.
        /// </summary>
        public string ManagedIdentityClientId { get; set; }

        public bool UseLowerCase { get; set; }

        public string EndpointSuffix { get; set; }
    }
}
