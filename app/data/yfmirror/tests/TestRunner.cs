// Console entry point for the YFMirror logic tests (no UI).
// Build with all files of app/data/yfmirror and run, see release/test_gui.ps1.

using System;

namespace YFMirror
{
    internal static class TestRunner
    {
        private static int Main()
        {
            try
            {
                LogicTests.Run();
                Console.WriteLine("YFMirror logic tests passed");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("YFMirror logic tests FAILED: " + ex);
                return 1;
            }
        }
    }
}
