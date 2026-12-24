using MediatR;

namespace Strive.Core.Services.DeviceRecording.Requests
{
    public record StartDeviceRecordingRequest(Participant Participant) : IRequest;
}
