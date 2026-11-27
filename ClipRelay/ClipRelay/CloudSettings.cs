namespace ClipRelay
{
	public static class CloudSettings
	{
		public const string SectionName = "Cloud";
		public const string BaseUrl = "BaseUrl";
		public const string ClientCertificatePath = "ClientCertificatePath";
		public const string ClientCertificatePassword = "ClientCertificatePassword";

#if DEBUG
		public const string LocalDebugHttpHeader = "X-ClipRelay-Local-Debug";
#endif
	}
}
