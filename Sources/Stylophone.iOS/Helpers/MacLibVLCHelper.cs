using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using LibVLCSharp.Shared;

namespace Stylophone.iOS.Helpers
{
    /// <summary>
    /// LibVLC for iOS has no Catalyst variant, so Mac Catalyst apps bundle its macOS version instead. (see the csproj)
    /// However, LibVLCSharp on Catalyst won't look for this version of LibVLC by itself, so we have to load it manually beforehand. 
    /// Once that's done, we override the "loaded" bool in LibVLCSharp with reflection hax.  
    /// 
    /// This is totally not brittle and won't break as soon as I update LibVLC.
    /// </summary>
    public static class MacLibVLCHelper
    {
        public static void Load()
        {
            try
            {
                var architecture = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "osx-arm64" : "osx-x64";
                var libDirectory = Path.Combine(AppContext.BaseDirectory, "libvlc", architecture, "lib");

                // libvlc finds libvlccore through @rpath without carrying an rpath itself: load the core first so it uses that one
                NativeLibrary.Load(Path.Combine(libDirectory, "libvlccore.dylib"));
                var libvlc = NativeLibrary.Load(Path.Combine(libDirectory, "libvlc.dylib"));

                // Point LibVLCSharp's imports at it...
                NativeLibrary.SetDllImportResolver(typeof(LibVLC).Assembly,
                    (name, assembly, searchPath) => name == "libvlc" ? libvlc : IntPtr.Zero);

                // ...and skip its own loading, which would go looking for Windows libraries
                typeof(Core).GetField("_libvlcLoaded", BindingFlags.NonPublic | BindingFlags.Static)?.SetValue(null, true);
            }
            catch (Exception e)
            {
                System.Diagnostics.Debug.WriteLine("Couldn't load libvlc: " + e);
            }
        }
    }
}
