#nullable disable
using System;
using System.IO;
using Autodesk.AutoCAD.DatabaseServices;

namespace C3DPlugin
{
    /// <summary>Where the running Civil 3D is installed, whatever its version or drive.</summary>
    internal static class CivilInstall
    {
        public static string ProgramFolder => Path.GetDirectoryName(typeof(Database).Assembly.Location) ?? "";

        /// <summary>Release year, from the engine version: 25.0 is 2025, 25.1 is 2026, 26.0 is 2027.</summary>
        public static int Year
        {
            get
            {
                var version = typeof(Database).Assembly.GetName().Version;
                return version.Major == 25 ? 2025 + version.Minor : 2001 + version.Major;
            }
        }

        public static string ContentFolder => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Autodesk", $"C3D {Year}", "enu");
    }
}
