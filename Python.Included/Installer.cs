/*

Copyright (c) 2020 by Meinrad Recheis (meinrad.recheis@gmail.com)

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.

 */

using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Python.Included
{
    public static class Installer
    {
        public const string PYTHON_VERSION = "python313";

        /// <summary>
        /// Path to install python. If needed, set before calling SetupPython().
        /// <para>Default is: Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)</para>
        /// </summary>
        public static string InstallPath { get; set; } = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        /// <summary>
        /// Name of the python directory. If needed, set before calling SetupPython().
        /// Defaults to python-3.13.12-embed-amd64 on Windows and an architecture-specific directory on macOS.
        /// </summary>
        public static string InstallDirectory { get; set; } = RuntimeInformation.IsOSPlatform(OSPlatform.OSX)
            ? "python-3.13.12-macos-" + RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()
            : "python-3.13.12-embed-amd64";

        /// <summary>
        /// The full path to the Python directory. Customize this by setting InstallPath and InstallDirectory
        /// </summary>
        public static string EmbeddedPythonHome => Path.Combine(InstallPath, InstallDirectory);

        /// <summary>
        /// Subscribe to this event to get installation log messages 
        /// </summary>
        public static event Action<string> LogMessage;

        private static void Log(string message)
        {
            LogMessage?.Invoke(message);
        }

        public static async Task SetupPython(Action<float> progress = null, CancellationToken token = default, bool force = false)
        {
            if (!PythonEnv.DeployEmbeddedPython)
                return;

            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                await SetupMacPython(progress, token, force).ConfigureAwait(false);
                return;
            }

            if (Runtime.Runtime.PythonDLL == null)
                Runtime.Runtime.PythonDLL = "python313.dll"; // <-- note: since pythonnet v3.0.1 this can not be set multiple times!

            try
            {
                Python.Deployment.Installer.LogMessage += Log;
                Python.Deployment.Installer.Source = GetInstallationSource();
                Python.Deployment.Installer.PythonDirectoryName = InstallDirectory;
                Python.Deployment.Installer.InstallPath = InstallPath;
                await Python.Deployment.Installer.SetupPython(progress, token, force).ConfigureAwait(false);
            }
            finally
            {
                Python.Deployment.Installer.LogMessage -= Log;
            }
        }

        private static async Task SetupMacPython(Action<float> progress, CancellationToken token, bool force)
        {
            string architecture;
            string checksum;
            switch (RuntimeInformation.ProcessArchitecture)
            {
                case Architecture.Arm64:
                    architecture = "aarch64";
                    checksum = "267592285674e21982d84f2cd0b56e13e63ce60c3e85ffb0d67a842edaf5b5e9";
                    break;
                case Architecture.X64:
                    architecture = "x86_64";
                    checksum = "07833bcaf50c80065db8a21d7ae0459939d95e3cf399ce8f7df908ddfc4d275f";
                    break;
                default:
                    throw new PlatformNotSupportedException("macOS Python requires an x64 or arm64 process.");
            }

            var python = Path.Combine(EmbeddedPythonHome, "bin", "python3");
            var library = Path.Combine(EmbeddedPythonHome, "lib", "libpython3.13.dylib");
            var marker = Path.Combine(EmbeddedPythonHome, ".python-included-complete");
            if (force && Runtime.PythonEngine.IsInitialized)
                throw new InvalidOperationException("Cannot reinstall Python after PythonEngine is initialized.");
            if (force || !File.Exists(marker) || !File.Exists(python) || !File.Exists(library))
            {
                token.ThrowIfCancellationRequested();
                Directory.CreateDirectory(InstallPath);
                var name = $"cpython-3.13.12+20260303-{architecture}-apple-darwin-install_only.tar.gz";
                var archive = Path.Combine(InstallPath, name);
                if (!File.Exists(archive))
                {
                    Log("Downloading macOS Python...");
                    await Python.Deployment.Downloader.Download(
                        "https://github.com/astral-sh/python-build-standalone/releases/download/20260303/" + name.Replace("+", "%2B"),
                        archive, progress, token).ConfigureAwait(false);
                }

                using (var sha = SHA256.Create())
                using (var stream = File.OpenRead(archive))
                {
                    var actual = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
                    if (actual != checksum)
                    {
                        stream.Dispose();
                        File.Delete(archive);
                        throw new InvalidDataException("Downloaded macOS Python archive failed its SHA-256 check.");
                    }
                }

                Directory.CreateDirectory(EmbeddedPythonHome);
                File.Delete(marker);
                var startInfo = new ProcessStartInfo
                {
                    FileName = "/usr/bin/tar",
                    Arguments = $"-xzf \"{archive.Replace("\\", "\\\\").Replace("\"", "\\\"")}\" -C \"{EmbeddedPythonHome.Replace("\\", "\\\\").Replace("\"", "\\\"")}\" --strip-components 1",
                    UseShellExecute = false,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                using (var process = Process.Start(startInfo))
                using (token.Register(() => { if (!process.HasExited) process.Kill(); }))
                {
                    var error = await process.StandardError.ReadToEndAsync().ConfigureAwait(false);
                    await Task.Run(() => process.WaitForExit()).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    if (process.ExitCode != 0)
                        throw new IOException("Unable to extract macOS Python: " + error);
                }
                if (!File.Exists(python) || !File.Exists(library))
                    throw new InvalidDataException("The macOS Python archive did not contain the expected runtime.");
                File.WriteAllText(marker, checksum);
            }

            if (Runtime.Runtime.PythonDLL == null)
                Runtime.Runtime.PythonDLL = library;
            if (!Runtime.PythonEngine.IsInitialized)
                Runtime.PythonEngine.PythonHome = EmbeddedPythonHome;
        }

        private static Python.Deployment.Installer.InstallationSource GetInstallationSource()
        {
            return new Python.Deployment.Installer.EmbeddedResourceInstallationSource()
            {
                Assembly = typeof(PythonEnv).Assembly,
                ResourceName = "python-3.13.12-embed-amd64.zip",
            };
        }

        /// <summary>
        /// Install a python library (.whl file) in the embedded python installation of Python.Included
        ///
        /// Note: Installing python packages using a custom wheel may result in an invalid python environment if the packages don't match the python version.
        /// To be safe, use pip by calling Installer.PipInstallModule.
        /// </summary>
        /// <param name="assembly">The assembly containing the embedded wheel</param>
        /// <param name="resource_name">Name of the embedded wheel file i.e. "numpy-1.16.3-cp37-cp37m-win_amd64.whl"</param>
        /// <param name="force"></param>
        /// <returns></returns>
        public static async Task InstallWheel(Assembly assembly, string resource_name, bool force = false)
        {
            try
            {
                Python.Deployment.Installer.LogMessage += Log;
                Python.Deployment.Installer.Source = GetInstallationSource();
                Python.Deployment.Installer.PythonDirectoryName = InstallDirectory;
                Python.Deployment.Installer.InstallPath = InstallPath;
                await Python.Deployment.Installer.InstallWheel(assembly, resource_name, force).ConfigureAwait(false);
            }
            finally
            {
                Python.Deployment.Installer.LogMessage -= Log;
            }
        }

        /// <summary>
        /// Uses the local python-embedded pip module to install a python library (.whl file) in the embedded python installation of Python.Included
        ///
        /// Note: Installing python packages using a custom wheel may result in an invalid python environment if the packages don't match the python version.
        /// To be safe, use pip by calling Installer.PipInstallModule.
        /// </summary>
        /// <param name="assembly">The assembly containing the embedded wheel</param>
        /// <param name="resource_name">Name of the embedded wheel file i.e. "numpy-1.16.3-cp37-cp37m-win_amd64.whl"</param>
        /// <param name="force"></param>
        /// <returns></returns>
        public static async Task PipInstallWheel(Assembly assembly, string resource_name, bool force = false, CancellationToken token = default)
        {
            try
            {
                Python.Deployment.Installer.LogMessage += Log;
                Python.Deployment.Installer.Source = GetInstallationSource();
                Python.Deployment.Installer.PythonDirectoryName = InstallDirectory;
                Python.Deployment.Installer.InstallPath = InstallPath;
                await Python.Deployment.Installer.PipInstallWheel(assembly, resource_name, force, token).ConfigureAwait(false);
            }
            finally
            {
                Python.Deployment.Installer.LogMessage -= Log;
            }
        }

        /// <summary>
        /// Uses pip to find and install the specified package.
        /// </summary>
        /// <param name="module_name">The module/package to install </param>
        /// <param name="force">When true, reinstall the packages even if it is already up-to-date.</param>
        public static async Task PipInstallModule(string module_name, string version = "", bool force = false, Action<float> progress = null, CancellationToken token = default)
        {
            try
            {
                Python.Deployment.Installer.LogMessage += Log;
                Python.Deployment.Installer.Source = GetInstallationSource();
                Python.Deployment.Installer.PythonDirectoryName = InstallDirectory;
                Python.Deployment.Installer.InstallPath = InstallPath;
                await Python.Deployment.Installer.PipInstallModule(module_name, version, force, progress, token).ConfigureAwait(false);
            }
            finally
            {
                Python.Deployment.Installer.LogMessage -= Log;
            }
        }

        /// <summary>
        /// Download and install pip.
        /// </summary>
        /// <remarks>
        /// Creates the lib folder under <see cref="EmbeddedPythonHome"/> if it does not exist.
        /// </remarks>
        public static async Task InstallPip(Action<float> progress = null, CancellationToken token = default)
        {
            try
            {
                Python.Deployment.Installer.LogMessage += Log;
                Python.Deployment.Installer.Source = GetInstallationSource();
                Python.Deployment.Installer.PythonDirectoryName = InstallDirectory;
                Python.Deployment.Installer.InstallPath = InstallPath;
                await Python.Deployment.Installer.InstallPip(progress, token).ConfigureAwait(false);
            }
            finally
            {
                Python.Deployment.Installer.LogMessage -= Log;
            }
        }

        public static async Task<bool> TryInstallPip(Action<float> progress = null, CancellationToken token = default, bool force = false)
        {
            if (!IsPipInstalled() || force)
            {
                try
                {
                    await InstallPip(progress, token).ConfigureAwait(false);
                }
                catch
                {
                    if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
                        throw;
                    throw new FileNotFoundException("pip is not installed");
                }
            }
            return IsPipInstalled();
        }

        public static bool IsPythonInstalled()
        {
            return File.Exists(RuntimeInformation.IsOSPlatform(OSPlatform.OSX)
                ? Path.Combine(EmbeddedPythonHome, "bin", "python3")
                : Path.Combine(EmbeddedPythonHome, "python.exe"));
        }

        public static bool IsPipInstalled()
        {
            return RuntimeInformation.IsOSPlatform(OSPlatform.OSX)
                ? Directory.Exists(Path.Combine(EmbeddedPythonHome, "lib", "python3.13", "site-packages", "pip"))
                : File.Exists(Path.Combine(EmbeddedPythonHome, "Scripts", "pip.exe"));
        }

        public static bool IsModuleInstalled(string module)
        {
            if (!IsPythonInstalled())
                return false;
            string moduleDir = RuntimeInformation.IsOSPlatform(OSPlatform.OSX)
                ? Path.Combine(EmbeddedPythonHome, "lib", "python3.13", "site-packages", module)
                : Path.Combine(EmbeddedPythonHome, "Lib", "site-packages", module);
            return Directory.Exists(moduleDir) && File.Exists(Path.Combine(moduleDir, "__init__.py"));
        }
    }
}
