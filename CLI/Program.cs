using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Civil3DIPCCLI
{
    class Program
    {
        private static string PipeName = "Civil3DIPCBridge";
        private static int TimeoutMs = 5000;

        static int Main(string[] args)
        {
            if (args.Length == 0)
            {
                PrintUsage();
                return 0;
            }

            try
            {
                string json;
                if (args.Length >= 3 && args[0] == "--pipe")
                {
                    PipeName = args[1];
                    json = string.Join(" ", args, 2, args.Length - 2);
                }
                else
                {
                    json = string.Join(" ", args);
                }

                var result = SendRequest(json);
                Console.WriteLine(result);
                return 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine(JsonConvert.SerializeObject(new { success = false, error = ex.Message }));
                return 1;
            }
        }

        static void PrintUsage()
        {
            Console.WriteLine("Usage: Civil3DIPCCLI [--pipe <PipeName>] <json_request>");
            Console.WriteLine("Examples:");
            Console.WriteLine("  Civil3DIPCCLI \"{\\\"op\\\":\\\"get_context\\\",\\\"payload\\\":{}}\"");
            Console.WriteLine("  Civil3DIPCCLI \"{\\\"op\\\":\\\"run_command\\\",\\\"payload\\\":{\\\"command\\\":\\\"LINE 0,0 100,100\\\"},\\\"dryRun\\\":false}\"");
            Console.WriteLine("  Civil3DIPCCLI --pipe Civil3DUpdater \"{\\\"op\\\":\\\"load_dll\\\",\\\"payload\\\":{\\\"path\\\":\\\"C:\\\\\\\\TempCivil3D\\\\\\\\publish\\\\\\\\Civil3DIPCBridge_current.dll\\\"}}\"");
        }

        static string SendRequest(string json)
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut);
            client.Connect(TimeoutMs);

            var bytes = Encoding.UTF8.GetBytes(json + "\n");
            client.Write(bytes, 0, bytes.Length);

            var buffer = new byte[4096];
            var sb = new StringBuilder();
            int bytesRead;

            while ((bytesRead = client.Read(buffer, 0, buffer.Length)) > 0)
            {
                sb.Append(Encoding.UTF8.GetString(buffer, 0, bytesRead));
                try
                {
                    var result = JObject.Parse(sb.ToString());
                    return result.ToString(Formatting.Indented);
                }
                catch { }
            }

            return JsonConvert.SerializeObject(new { success = false, error = "No response" });
        }
    }
}
