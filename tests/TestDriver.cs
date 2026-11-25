using System;
using System.Reflection;

namespace TestDriver
{
    static class Program
    {
        static int Main(string[] args)
        {
            if (args.Length < 1)
            {
                Console.WriteLine("usage: Driver <suite.exe>");
                return 2;
            }

            Assembly asm = Assembly.LoadFrom(args[0]);
            Type t = asm.GetType("HyperFetchTests.TestSuite");
            if (t == null)
            {
                Console.WriteLine("suite type not found");
                return 2;
            }

            string[] tests = new string[]
            {
                "RunRangeIgnoringServerTest",
                "RunMisbehavingServerTest",
                "RunStalePlanTest",
                "RunPeValidationTest",
                "RunConcurrentWriteStressTest"
            };

            int failures = 0;
            foreach (string name in tests)
            {
                MethodInfo mi = t.GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static);
                if (mi == null)
                {
                    Console.WriteLine("{0,-32} MISSING", name);
                    failures++;
                    continue;
                }

                string result;
                try
                {
                    result = mi.Invoke(null, null) as string;
                }
                catch (TargetInvocationException tie)
                {
                    result = "threw " + (tie.InnerException != null ? tie.InnerException.GetType().Name + ": " + tie.InnerException.Message : tie.Message);
                }

                if (result == null)
                {
                    Console.WriteLine("{0,-32} PASS", name);
                }
                else
                {
                    Console.WriteLine("{0,-32} FAIL  {1}", name, result);
                    failures++;
                }
            }

            Console.WriteLine("failures: " + failures);
            return failures == 0 ? 0 : 1;
        }
    }
}