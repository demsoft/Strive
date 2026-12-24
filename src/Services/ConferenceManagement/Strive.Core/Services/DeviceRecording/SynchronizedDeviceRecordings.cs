using System;
using System.Collections.Generic;
using Strive.Core.Services.Synchronization;

namespace Strive.Core.Services.DeviceRecording
{
    /// <param name="Saving">The participants (participant id) who are saving the call on their own device, and since when.
    ///     Everybody in the call is shown who they are: nobody is recorded without knowing.</param>
    public record SynchronizedDeviceRecordings(IReadOnlyDictionary<string, DateTimeOffset> Saving)
    {
        public static readonly SynchronizedObjectId SyncObjId = new(SynchronizedObjectIds.DEVICE_RECORDINGS);
    }
}
