using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using NUnit.Framework;
using Python.Deployment;
using Python.Runtime;

namespace Python.Tests
{
    public class InstallationSourceTests
    {
        [SetUp]
        public void Setup()
        {
        }

        [Test]
        public async Task GetPythonVersion()
        {
            await Python.Included.Installer.SetupPython();
            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                Assert.IsTrue(Python.Included.Installer.IsPythonInstalled());
                Assert.IsTrue(Python.Included.Installer.IsPipInstalled());
                Assert.IsTrue(await Python.Included.Installer.TryInstallPip());
                await Python.Included.Installer.InstallPip();
                Assert.IsTrue(Python.Included.Installer.IsModuleInstalled("pip"));
                await Python.Included.Installer.SetupPython();
            }
            //Runtime.Runtime.PythonDLL = "python310.dll";
            PythonEngine.Initialize();
            dynamic sys = Py.Import("sys");
            Console.WriteLine("Python version: " + sys.version);
            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                Assert.That(sys.version.ToString(), Does.StartWith("3.13.12"));
                Assert.AreEqual(Python.Included.Installer.EmbeddedPythonHome, sys.prefix.ToString());
                dynamic pip = Py.Import("pip");
                Assert.IsNotNull(pip);
                await Python.Included.Installer.SetupPython();
            }
        }
    }
}