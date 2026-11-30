namespace UnityEngine
{
    // All production configuration/history paths resolve into this test's unique temporary directory.
    public static class Application
    {
        public static string dataPath;
    }
}

namespace MelonLoader
{
    public static class MelonLogger
    {
        public static void Msg(string message) => Console.WriteLine(message);
        public static void Warning(string message) => Console.WriteLine("WARNING " + message);
        public static void Error(string message) => Console.WriteLine("ERROR " + message);
    }
}
