![logo](art/python_included_nuget.png)

# Python.Included

Python.Included is an automatic deployment mechanism for .NET packages which depend on the embedded Python distribution. This allows  libraries depending on Python and/or Python packages to be deployed via Nuget without having to worry about any local Python installations. 

On Windows it packages the Python 3.13.12 x64 embedded distribution in its .NET assembly. On macOS, the first setup downloads a SHA-256-verified Python 3.13.12 distribution from [python-build-standalone](https://github.com/astral-sh/python-build-standalone); an internet connection is required. macOS Intel and Apple Silicon processes are supported. Subsequent runs reuse the installation. Python packages can be installed from wheels or using `pip`.

Note: Python.Included only implements deployment on top of [pythonnet_netstandard](https://github.com/henon/pythonnet_netstandard). If you do not need (or want) the automatic deployment of embedded Python you should use that.

### Getting Started

Just reference Python.Included via NuGet, call `await Installer.SetupPython();` and you are ready to interop with [Python.NET](http://pythonnet.github.io/). No local Python installation is required.

This short example initializes Python.Included and prints the version of the included Python installation by calling Python's `sys.version`:
```c#
using System;
using System.Threading.Tasks;
using Python.Included;
using Python.Runtime;

namespace NetCoreExample
{
    class Program
    {
        static async Task Main(string[] args)
        {
            await Installer.SetupPython();
            PythonEngine.Initialize();
            dynamic sys = Py.Import("sys");
            Console.WriteLine("Python version: " + sys.version);
        }
    }
}
```

Output (may differ due to updated Python version):
```
Python version: 3.7.3 (v3.7.3:ef4ec6ed12, Mar 25 2019, 22:22:05) [MSC v.1916 64 bit (AMD64)]
```

### Installing Python libraries (*.whl files) from embedded resources
An example of this usage is [Numpy.NET](https://github.com/SciSharp/Numpy.NET) which in `np.module.gen.cs` installs the numpy binary which it includes as embedded resource:

```c#
await Installer.SetupPython(force)
await Installer.InstallWheel(typeof(np).Assembly, "numpy-1.16.3-cp37-cp37m-win_amd64.whl")
PythonEngine.Initialize();
var numpy = Py.Import("numpy");
```

`Installer.InstallWheel(Assembly assembly, string resource_name)` loads the wheel from the given assembly and installs it into the embedded python installation. 

NOTE: Make sure the wheel matches Python 3.13 and the operating system and process architecture. Windows wheels cannot be used on macOS. Some packages require installation routines that are not supported by `InstallWheel`; use pip for those.

### Installing Python libraries with pip

You can install a current version of `pip3` and use that to install any python package:

```c#
await Installer.SetupPython();
await Installer.TryInstallPip();
await Installer.PipInstallModule("spacy");
PythonEngine.Initialize();
dynamic spacy = Py.Import("spacy");
Console.WriteLine("Spacy version: " + spacy.__version__);
```

Check out the example project `TestPipInstallation` to try it out.

### Project Status

Windows and macOS are supported by `Python.Included`. On macOS, the downloaded runtime is provided by python-build-standalone rather than python.org; see its [documented build-time path limitations](https://gregoryszorc.com/docs/python-build-standalone/main/quirks.html#references-to-build-time-paths) when compiling native extensions. The default `Python.Deployment` download source remains Windows-only. Help testing other platforms is welcome.

### Projects using Python.Included
* [Numpy.NET](https://github.com/SciSharp/Numpy.NET)
* [BHoM Python Toolkit](https://github.com/BHoM/Python_Toolkit) is a modified version of Python.Included

### License
Since Python.Included distributes Python, it is licensed under the [Python Software Foundation License (PSF)](https://docs.python.org/3/license.html) like Python itself. 

### Links
* [Project Announcement](https://henon.wordpress.com/2019/06/05/using-python-libraries-in-net-without-a-python-installation/)

