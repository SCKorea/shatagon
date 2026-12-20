using System.IO;

namespace SCTool_Redesigned.Global
{
    public static class GameConstants
    {
        public const string BinFolderName = "Bin64";
        public const string DataFolderName = "data";
        public const string GameFolderName = "StarCitizen";
        public const string GameExeName = "StarCitizen.exe";
        public const string UserConfigName = "user.cfg";

        public static string GetGameModePath(string gamePath, string mode) => Path.Combine(gamePath, mode);

        public static string GetGameExePath(string gameModePath) => Path.Combine(gameModePath, BinFolderName, GameExeName);

        public static string GetDataFolderPath(string gameModePath) => Path.Combine(gameModePath, DataFolderName);

        public static string GetUserConfigPath(string gameModePath) => Path.Combine(gameModePath, UserConfigName);
    }
}
