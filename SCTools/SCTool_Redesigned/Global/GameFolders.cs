using System;
using System.Collections.Generic;
using System.IO;

namespace SCTool_Redesigned.Global
{
    public static class GameFolders
    {
        public static List<GameInfo> GetGameModes(string gameFolder)
        {
            List<GameInfo> gameModes = [];

            if (string.IsNullOrEmpty(gameFolder) || !Directory.Exists(gameFolder))
            {
                return gameModes;
            }

            DirectoryInfo folder = new DirectoryInfo(gameFolder);
            if (!folder.Exists)
            {
                return gameModes;
            }

            foreach (var childFolder in folder.GetDirectories())
            {
                GameInfo? gameInfo = GameInfo.Create(childFolder.Name, gameFolder);
                if (gameInfo != null)
                {
                    gameModes.Add(gameInfo);
                }
            }

            return gameModes;
        }

        public static string? SearchGameFolder(string searchPath)
        {
            var directory = new DirectoryInfo(searchPath);
            if (!directory.Exists)
            {
                return null;
            }

            if (GetGameModes(searchPath).Count > 0)
            {
                return searchPath;
            }

            if (string.Compare(directory.Name, GameConstants.BinFolderName, StringComparison.OrdinalIgnoreCase) == 0)
            {
                return directory.Parent?.Parent?.FullName;
            }

            var searchFolder = Path.Combine(searchPath, GameConstants.GameFolderName);
            return Directory.Exists(searchFolder) ? searchFolder : searchPath;
        }
    }
}
