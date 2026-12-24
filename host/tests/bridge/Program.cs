// Runs the client's CatBridge on Linux against a pseudo-terminal, for test_bridge.py.
using ScuLan101.Client;
string port = args[0]; int pi = int.Parse(args[1]);
CatBridge bridge = new(port, "127.0.0.1", pi, false);
using CancellationTokenSource stop = new(TimeSpan.FromSeconds(double.Parse(args[2])));
Task run = bridge.RunAsync(stop.Token);
while (!run.IsCompleted) { Console.WriteLine("STATE " + bridge.State); await Task.Delay(500); }
