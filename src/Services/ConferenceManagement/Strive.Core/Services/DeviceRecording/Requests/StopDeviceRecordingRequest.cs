using MediatR;

namespace Strive.Core.Services.DeviceRecording.Requests
{
    public record StopDeviceRecordingRequest(Participant Participant) : IRequest;
}
