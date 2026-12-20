using System.IO;

namespace SCTool_Redesigned.Utils
{
    public static class FileUtils
    {
        public static bool DeleteFileNoThrow(string path)
        {
            try
            {
                File.Delete(path);
            }
            catch
            {
                return false;
            }
            return true;
        }

        public static bool DeleteDirectoryNoThrow(DirectoryInfo dir, bool recursive)
        {
            try
            {
                dir.Delete(recursive);
            }
            catch
            {
                return false;
            }
            return true;
        }
    }
}
