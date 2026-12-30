using Queues;
using Queues.Drivers;
using Statewalk.Driver;

// Drives the inner models through the race build: Queues.Race mutex | messages [fault]. The faults are those of Queues.Fault:
//   mutex:    LostWakeUp, LooksBeforeLocking
//   messages: DeliveredTwice, LostWithItsConsumer
var fault = args.Length > 1 ? Enum.Parse<Fault>(args[1]) : Fault.None;
return await DriverHost.RunAsync(args.FirstOrDefault() switch
{
    "mutex" => new MutexSteps(fault),
    "messages" => new MessageSteps(fault),
    _ => throw new ArgumentException("which queue: mutex or messages"),
});
