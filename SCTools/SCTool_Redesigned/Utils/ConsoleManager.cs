using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;

namespace SCTool_Redesigned.Utils
{
    [SuppressUnmanagedCodeSecurity]
    public static class ConsoleManager
    {
        private const string Kernel32_DllName = "kernel32.dll";

        [DllImport(Kernel32_DllName)]
        private static extern bool AllocConsole();

        [DllImport(Kernel32_DllName)]
        private static extern IntPtr GetConsoleWindow();

        public static bool HasConsole => GetConsoleWindow() != IntPtr.Zero;

        public static void Show()
        {
            if (!HasConsole)
            {
                AllocConsole();
                InvalidateOutAndError();
            }
        }

        private static void InvalidateOutAndError()
        {
            var consoleOut = new StreamWriter(Console.OpenStandardOutput())
            {
                AutoFlush = true
            };
            Console.SetOut(consoleOut);

            var consoleError = new StreamWriter(Console.OpenStandardError())
            {
                AutoFlush = true
            };
            Console.SetError(consoleError);
        }
    }
}
