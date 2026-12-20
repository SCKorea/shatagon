namespace SCTool_Redesigned.Update
{
    public interface IDownloadProgress
    {
        void ReportContentSize(long value);
        void ReportDownloadedSize(long value);
    }
}
