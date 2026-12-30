using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Strive.Core.Services.Recording.Gateways
{
    public interface IRecordingRepo
    {
        Task<bool> TryCreate(ConferenceRecording recording);

        Task<ConferenceRecording?> FindById(string recordingId);

        Task<ConferenceRecording?> FindByShareToken(string shareToken);

        /// <summary>
        ///     The recording of the conference that is not finished (starting, recording or finalizing)
        /// </summary>
        Task<ConferenceRecording?> FindActiveOfConference(string conferenceId);

        Task<IReadOnlyList<ConferenceRecording>> FindOfConference(string conferenceId);

        /// <summary>The recordings that a participant started, newest first (at most the given number)</summary>
        Task<IReadOnlyList<ConferenceRecording>> FindStartedBy(string participantId, int limit);

        /// <summary>The recordings of an organization of another application, newest first</summary>
        Task<IReadOnlyList<ConferenceRecording>> FindOfHrmOwner(string owner, int limit);

        /// <summary>The bytes that the recordings of that organization take in the storage</summary>
        Task<long> SumSizeOfHrmOwner(string owner);

        Task<IReadOnlyList<ConferenceRecording>> FindExpired(DateTimeOffset now);

        /// <summary>
        ///     Recordings that are not finished and started before the date (the recorder may have died)
        /// </summary>
        Task<IReadOnlyList<ConferenceRecording>> FindUnfinishedStartedBefore(DateTimeOffset date);

        Task Update(ConferenceRecording recording);

        /// <summary>
        ///     Adds one request without rewriting the rest of the recording
        /// </summary>
        Task AddAccessRequest(string recordingId, RecordingAccessRequest request);

        /// <summary>
        ///     Replaces one request, only while it still has the status the caller read. False: somebody else decided first.
        /// </summary>
        Task<bool> ReplaceAccessRequest(string recordingId, RecordingAccessRequest request, string expectedStatus);

        Task Delete(string recordingId);
    }
}
