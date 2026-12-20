namespace SCTool_Redesigned.Localization
{
    public enum InstallStatus
    {
        Success,
        PackageError,
        VerifyError,
        FileError,
        UnknownError
    }

    public enum UninstallStatus
    {
        Success,
        Partial,
        Failed
    }

    public enum LocalizationInstallationType
    {
        None,
        Enabled,
        Disabled
    }

    public interface ILocalizationInstaller
    {
        InstallStatus Install(string zipFileName, string destinationFolder);
        UninstallStatus Uninstall(string destinationFolder);
        LocalizationInstallationType GetInstallationType(string destinationFolder);
        LocalizationInstallationType RevertLocalization(string destinationFolder);
    }
}
