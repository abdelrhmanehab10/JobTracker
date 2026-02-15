using System.Threading.Channels;
using WinTrack.Core.Models;

namespace WinTrack.App.Services;

public sealed class EventChannel
{
    public EventChannel()
    {
        Channel = System.Threading.Channels.Channel.CreateBounded<ActivityEvent>(new BoundedChannelOptions(8192)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropOldest
        });
    }

    public Channel<ActivityEvent> Channel { get; }
}
