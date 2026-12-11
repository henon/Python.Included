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
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Python.Deployment
{
    public static partial class Installer
    {
        /// <summary>
        /// Path to install python. If needed, set before calling SetupPython().
        /// <para>Default is: Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)</para>
        /// </summary>
        public static string InstallPath { get; set; } = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        /// <summary>
        /// Name of the python directory. If left null, this is directly derived from the python distribution that is installed. If needed, set before calling SetupPython().
        /// For instance, if you install https://www.python.org/ftp/python/3.7.3/python-3.7.3-embed-amd64.zip the directory defaults to python-3.7.3-embed-amd64
        /// </summary>
        public static string PythonDirectoryName { get; set; } = null;

        public static InstallationSource Source { get; set; } = new DownloadInstallationSource() { DownloadUrl = @"https://www.python.org/ftp/python/3.7.3/python-3.7.3-embed-amd64.zip" };

        /// <summary>
        /// The full path to the Python directory. Customize this by setting InstallPath and InstallDirectory
        /// </summary>
        public static string EmbeddedPythonHome
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(PythonDirectoryName))
                    return Path.Combine(InstallPath, PythonDirectoryName);
                return Path.Combine(InstallPath, Source.GetPythonDistributionName());
            }
        }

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
            Environment.SetEnvironmentVariable("PATH", $"{EmbeddedPythonHome};" + Environment.GetEnvironmentVariable("PATH"));
            if (!force && Directory.Exists(EmbeddedPythonHome) && File.Exists(Path.Combine(EmbeddedPythonHome, "python.exe"))) // python seems installed, so exit
                return;
            var zip = await Source.RetrievePythonZip(InstallPath, progress, token).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(zip))
            {
                Log("SetupPython: Error obtaining zip file from installation source");
                return;
            }
            await Task.Run(() =>
            {
                try
                {
                    //ZipFile.ExtractToDirectory(zip, zip.Replace(".zip", ""));
                    ZipFile.ExtractToDirectory(zip, EmbeddedPythonHome);

                    // allow pip on embedded python installation
                    // see https://github.com/pypa/pip/issues/4207#issuecomment-281236055
                    var pth = Path.Combine(EmbeddedPythonHome, Source.GetPythonVersion() + "._pth");
                    File.Delete(pth);
                }
                catch (Exception e)
                {
                    Log("SetupPython: Error extracting zip file: " + zip);
                }
            }).ConfigureAwait(false);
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
            var key = GetResourceKey(assembly, resource_name);
            if (string.IsNullOrWhiteSpace(key))
                throw new ArgumentException($"The resource '{resource_name}' was not found in assembly '{assembly.FullName}'");

            var module_name = resource_name.Split('-').FirstOrDefault();
            if (string.IsNullOrWhiteSpace(module_name))
                throw new ArgumentException($"The resource name '{resource_name}' did not contain a valid module name");

            var lib = GetLibDirectory();

            var module_path = Path.Combine(lib, module_name);
            if (!force && Directory.Exists(module_path))
                return;

            var wheelPath = Path.Combine(lib, key);
            await Task.Run(() =>
            {
                CopyEmbeddedResourceToFile(assembly, key, wheelPath, force);
            }).ConfigureAwait(false);

            await InstallLocalWheel(wheelPath, lib).ConfigureAwait(false);

            File.Delete(wheelPath);
        }

        /// <summary>
        /// Install a python library (.whl file) in the embedded python installation of Python.Included
        /// Note: Installing python packages using a custom wheel may result in an invalid python environment if the packages don't match the python version.
        /// To be safe, use pip by calling Installer.PipInstallModule.
        /// </summary>
        /// <param name="wheelPath">The wheel file path.</param>
        /// <param name="force">if set to <c>true</c> [force].</param>
        /// <exception cref="ArgumentException">
        /// The resource '{resource_name}' was not found in assembly '{assembly.FullName}'
        /// or
        /// The resource name '{resource_name}' did not contain a valid module name
        /// </exception>
        public static async Task InstallWheel(string wheelPath, bool force = false)
        {
            var moduleName = GetModuleNameFromWheelFile(wheelPath);
            var lib = GetLibDirectory();

            var modulePath = Path.Combine(lib, moduleName);
            if (!force && Directory.Exists(modulePath))
                return;

            await InstallLocalWheel(wheelPath, lib).ConfigureAwait(false);
        }

        private static string GetModuleNameFromWheelFile(string wheelPath)
        {
            var fileName = Path.GetFileName(wheelPath);
            var moduleName = fileName.Split('-').FirstOrDefault();
            if (string.IsNullOrWhiteSpace(moduleName))
            {
                throw new ArgumentException($"The file name '{fileName}' did not contain a valid module name");
            }
            return moduleName;
        }

        private static string GetLibDirectory()
        {
            var lib = RuntimeInformation.IsOSPlatform(OSPlatform.OSX)
                ? Path.Combine(EmbeddedPythonHome, "lib", "python3.13", "site-packages")
                : Path.Combine(EmbeddedPythonHome, "Lib");
            if (!Directory.Exists(lib))
            {
                Directory.CreateDirectory(lib);
            }
            return lib;
        }

        private static async Task InstallLocalWheel(string wheelPath, string lib)
        {
            await Task.Run(() =>
            {
                try
                {
                    using (var zip = ZipFile.OpenRead(wheelPath))
                    {
                        var allFilesAlreadyPresent = AreAllFilesAlreadyPresent(zip, lib);
                        if (!allFilesAlreadyPresent)
                        {
                            zip.ExtractToDirectory(lib);
                        }
                    }
                }
                catch (Exception)
                {
                    Console.WriteLine("Error extracting zip file: " + wheelPath);
                    if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
                        throw;
                }

                // modify _pth file
                var pth = Path.Combine(EmbeddedPythonHome, Source.GetPythonVersion() + "._pth");
                if (File.Exists(pth) && !File.ReadAllLines(pth).Contains("./Lib"))
                    File.AppendAllLines(pth, new[] { "./Lib" });
            }).ConfigureAwait(false);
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
            string key = GetResourceKey(assembly, resource_name);
            if (string.IsNullOrWhiteSpace(key))
                throw new ArgumentException($"The resource '{resource_name}' was not found in assembly '{assembly.FullName}'");
            string module_name = resource_name.Split('-').FirstOrDefault();
            if (string.IsNullOrWhiteSpace(module_name))
                throw new ArgumentException($"The resource name '{resource_name}' did not contain a valid module name");
            string libDir = GetLibDirectory();
            if (!Directory.Exists(libDir))
                Directory.CreateDirectory(libDir);
            string module_path = Path.Combine(libDir, module_name);
            if (!force && Directory.Exists(module_path))
                return;

            string wheelPath = Path.Combine(libDir, RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? resource_name : key);
            CopyEmbeddedResourceToFile(assembly, key, wheelPath, force);

            await TryInstallPip(token: token).ConfigureAwait(false);

            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
                await RunPipCommand($"-m pip install \"{wheelPath}\"", token).ConfigureAwait(false);
            else
                await RunCommand($"\"{Path.Combine(EmbeddedPythonHome, "Scripts", "pip3")}\" install \"{wheelPath}\"", token).ConfigureAwait(false);
        }

        private static void CopyEmbeddedResourceToFile(Assembly assembly, string resourceName, string filePath, bool force = false)
        {
            if (!force && File.Exists(filePath))
                return;
            var key = GetResourceKey(assembly, resourceName);
            if (key == null)
                Log($"Error: Resource name '{resourceName}' not found in assembly {assembly.FullName}!");
            try
            {
                using (Stream stream = assembly.GetManifestResourceStream(key))
                using (var file = new FileStream(filePath, FileMode.Create))
                {
                    if (stream == null)
                    {
                        Log($"CopyEmbeddedResourceToFile: Resource name '{resourceName}' not found!");
                        throw new ArgumentException($"Resource name '{resourceName}' not found!");
                    }
                    stream.CopyTo(file);
                }
            }
            catch (Exception e)
            {
                Log($"Error: unable to extract embedded resource '{resourceName}' from  {assembly.FullName}: " +
                    e.Message);
                if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
                    throw;
            }
        }

        public static string GetResourceKey(Assembly assembly, string embedded_file)
        {
            return assembly.GetManifestResourceNames().FirstOrDefault(x => x.Contains(embedded_file));
        }

        /// <summary>
        /// Uses pip to find and install the specified package.
        /// </summary>
        /// <param name="module_name">The module/package to install </param>
        /// <param name="force">When true, reinstall the packages even if it is already up-to-date.</param>
        /// <param name="runInBackground">
        /// Indicates that no command windows will be visible and the process will automatically
        /// terminate when complete. When true, the command window must be manually closed before
        /// processing will continue.
        /// </param>
        public static async Task PipInstallModule(string module_name, string version = "", bool force = false, Action<float> progress = null, CancellationToken token = default)
        {
            await TryInstallPip(progress, token, force).ConfigureAwait(false);

            if (IsModuleInstalled(module_name) && !force)
                return;

            string forceInstall = force ? " --force-reinstall" : "";
            if (version.Length > 0)
                version = $"=={version}";

            await RunPipCommand(
                $"-u -m pip install \"{module_name}{version}\" --no-cache-dir --progress-bar raw{forceInstall}",
                token,
                progress).ConfigureAwait(false);
        }

        /// <summary>
        /// Download and install pip.
        /// </summary>
        /// <remarks>
        /// Creates the lib folder under <see cref="EmbeddedPythonHome"/> if it does not exist.
        /// </remarks>
        /// <param name="runInBackground">
        /// Indicates that no command windows will be visible and the process will automatically
        /// terminate when complete. When true, the command window must be manually closed before
        /// processing will continue.
        /// </param>
        public static async Task InstallPip(Action<float> progress = null, CancellationToken token = default)
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                await RunPipCommand("-m ensurepip --upgrade", token, progress).ConfigureAwait(false);
                return;
            }

            string libDir = Path.Combine(EmbeddedPythonHome, "Lib");

            if (!Directory.Exists(libDir))
                Directory.CreateDirectory(libDir);

            string getPipUrl = @"https://bootstrap.pypa.io/get-pip.py";
            string getPipFilePath = Path.Combine(libDir, "get-pip.py");

            try
            {
                Log("Downloading Pip...");
                await Downloader.Download(getPipUrl, getPipFilePath, p => { Log($"{p:F2}%"); progress?.Invoke(p); }).ConfigureAwait(false);
                Log("Done!");
            }
            catch (Exception ex)
            {
                Log($"There was a problem downloading pip: {ex.Message}");
                return;
            }

            await RunCommand($"cd \"{EmbeddedPythonHome}\" && python.exe Lib\\get-pip.py", token).ConfigureAwait(false);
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

        public static async Task RunCommand(string command, CancellationToken token)
        {
            Process process = new Process();
            try
            {
                string args = null;
                string filename = null;
                ProcessStartInfo startInfo = new ProcessStartInfo();
                if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
                {
                    filename = "/bin/bash";
                    args = $"-c \"{command.Replace("\\", "\\\\").Replace("\"", "\\\"")}\"";
                }
                else if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
                {
                    // Unix/Linux/macOS specific command execution
                    filename = "/bin/bash";
                    args = $"-c \"{command} \"";
                }
                else
                {
                    // Windows specific command execution
                    filename = "cmd.exe";
                    args = $"/C \"{command}\"";
                }
                Log($"> {filename} {args}");
                startInfo = new ProcessStartInfo
                {
                    FileName = filename,
                    WorkingDirectory = EmbeddedPythonHome,
                    Arguments = args,

                    // If the UseShellExecute property is true, the CreateNoWindow property value is ignored and a new window is created.
                    // .NET Core does not support creating windows directly on Unix/Linux/macOS and the property is ignored.

                    CreateNoWindow = true,
                    UseShellExecute = false, // necessary for stdout redirection
                    RedirectStandardError = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    WindowStyle = ProcessWindowStyle.Hidden,
                };
                process.StartInfo = startInfo;
                process.Start();
                // Note: see https://github.com/henon/Python.Included/issues/55#issuecomment-1634750418
                // as to why the following lines are commented out
                //process.BeginOutputReadLine();
                //process.BeginErrorReadLine();
                token.Register(() =>
                {
                    try
                    {
                        if (!process.HasExited)
                            process.Kill();
                    }
                    catch (Exception) { /* ignore */ }
                });
                // The documentation for Process.StandardOutput says to read before you wait otherwise you can deadlock!
                string output = process.StandardOutput.ReadToEnd();
                Log(output);
                await Task.Run(() => { process.WaitForExit(); }, token).ConfigureAwait(false);
                if (process.ExitCode != 0)
                {
                    Log(process.StandardError.ReadToEnd());
                    Log(" => exit code " + process.ExitCode);
                }
            }
            catch (Exception e)
            {
                Log($"RunCommand: Error with command: '{command}'\r\n{e.Message}");
            }
            finally
            {
                process?.Dispose();
            }
        }

        private static async Task RunPipCommand(string pipArguments, CancellationToken token, Action<float> progress = null)
        {
            Process process = new Process();
            try
            {
                var pythonPath = RuntimeInformation.IsOSPlatform(OSPlatform.OSX)
                    ? Path.Combine(EmbeddedPythonHome, "bin", "python3")
                    : Path.Combine(EmbeddedPythonHome, "python.exe");

                Log($"> \"{pythonPath}\" {pipArguments}");

                var startInfo = new ProcessStartInfo
                {
                    FileName = pythonPath,
                    WorkingDirectory = EmbeddedPythonHome,
                    Arguments = pipArguments,
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardError = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    WindowStyle = ProcessWindowStyle.Hidden,
                };

                // pip-specific output/format settings
                startInfo.Environment["PYTHONUNBUFFERED"] = "1";
                startInfo.Environment["PYTHONIOENCODING"] = "utf-8";
                startInfo.Environment["PIP_NO_COLOR"] = "1";
                startInfo.Environment["COLUMNS"] = "200";

                process.StartInfo = startInfo;
                process.Start();

                token.Register(() =>
                {
                    try { if (!process.HasExited) process.Kill(); }
                    catch (Exception) { /* ignore */ }
                });

                var readStdOut = ReadStreamAsync(process.StandardOutput, line =>
                {
                    Log($"[OUT] '{line}'");
                    ParsePipProgress(line, progress);
                }, token);

                var readStdErr = ReadStreamAsync(process.StandardError, line =>
                {
                    Log($"[ERR] '{line}'");
                    Console.WriteLine(line);
                }, token);

                await Task.WhenAll(readStdOut, readStdErr).ConfigureAwait(false);
                await Task.Run(() => process.WaitForExit(), token).ConfigureAwait(false);

                if (process.ExitCode == 0)
                    progress?.Invoke(100.0f);

                Log(" => exit code " + process.ExitCode);
                if (process.ExitCode != 0 && RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
                    throw new InvalidOperationException("Python command failed with exit code " + process.ExitCode);
            }
            catch (OperationCanceledException)
            {
                Log("RunPipCommand: Cancelled");
                if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
                    throw;
            }
            catch (Exception e)
            {
                Log($"RunPipCommand: Error with arguments: '{pipArguments}'\r\n{e.Message}");
                if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
                    throw;
            }
            finally
            {
                process?.Dispose();
            }
        }

        private static async Task ReadStreamAsync(StreamReader reader, Action<string> callback, CancellationToken token)
        {
            var sb = new System.Text.StringBuilder();
            char[] buf = new char[1];

            while (!reader.EndOfStream && !token.IsCancellationRequested)
            {
                int read = await reader.ReadAsync(buf, 0, 1).ConfigureAwait(false);
                if (read == 0) break;

                char c = buf[0];
                if (c == '\n' || c == '\r')
                {
                    if (sb.Length > 0)
                    {
                        callback(sb.ToString());
                        sb.Clear();
                    }
                }
                else
                {
                    sb.Append(c);
                }
            }

            if (sb.Length > 0)
                callback(sb.ToString());
        }

        private static void ParsePipProgress(string line, Action<float> progress)
        {
            if (progress == null) return;

            var match = System.Text.RegularExpressions.Regex.Match(
                line, @"Progress (\d+) of (\d+)"
            );

            if (match.Success)
            {
                if (long.TryParse(match.Groups[1].Value, out long current) &&
                    long.TryParse(match.Groups[2].Value, out long total) &&
                    total > 0)
                {
                    float percent = (float)current / total * 100f;
                    progress(Math.Min(Math.Max(percent, 0f), 99f));
                }
            }
        }

        private static bool AreAllFilesAlreadyPresent(ZipArchive zip, string lib)
        {
            var allFilesAllReadyPresent = true;
            foreach (var entry in zip.Entries)
            {
                var fn = Path.Combine(lib, entry.FullName);
                if (!File.Exists(fn))
                {
                    allFilesAllReadyPresent = false;
                    break;
                }
            }

            return allFilesAllReadyPresent;
        }
    }
}