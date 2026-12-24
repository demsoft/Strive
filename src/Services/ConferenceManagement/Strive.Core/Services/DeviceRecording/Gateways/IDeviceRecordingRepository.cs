using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Strive.Core.Interfaces.Gateways;

namespace Strive.Core.Services.DeviceRecording.Gateways
{
    public interface IDeviceRecordingRepository : IStateRepository
    {
        /// <summary>
        ///     Raise the hand of a participant. Keeps the time of the first call if the hand is already started.
        /// </summary>
        /// <returns>Returns true if the hand was not started before</returns>
        ValueTask<bool> Start(Participant participant, DateTimeOffset startedAt);

        /// <returns>Returns true if the hand was started</returns>
        ValueTask<bool> Stop(Participant participant);

        ValueTask<IReadOnlyDictionary<string, DateTimeOffset>> GetAll(string conferenceId);
    }
}
