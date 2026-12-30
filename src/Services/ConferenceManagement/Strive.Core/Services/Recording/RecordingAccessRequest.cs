using System;

namespace Strive.Core.Services.Recording
{
    public static class RecordingAccessStatus
    {
        public const string Pending = "Pending";
        public const string Approved = "Approved";
        public const string Declined = "Declined";
    }

    /// <summary>
    ///     Somebody who was not on a meeting asks to open its recording, giving a reason. The person who recorded it
    ///     decides; when that cannot work the request is escalated to the organization's one named approver. Approval
    ///     opens the recording for a limited time only.
    /// </summary>
    public class RecordingAccessRequest
    {
        public string RequestId { get; set; } = "";

        /// <summary>
        ///     The participant id of who asks, and the name the application knows them by (its employee id)
        /// </summary>
        public string RequestedBy { get; set; } = "";

        public string RequestedByEmployee { get; set; } = "";

        public string Reason { get; set; } = "";

        public DateTimeOffset RequestedAt { get; set; }

        public string Status { get; set; } = RecordingAccessStatus.Pending;

        /// <summary>
        ///     True when the request went past the person who recorded it, to the named approver
        /// </summary>
        public bool Escalated { get; set; }

        public string? EscalationReason { get; set; }

        public DateTimeOffset? EscalatedAt { get; set; }

        /// <summary>
        ///     The person who recorded it declined before the request was escalated
        /// </summary>
        public bool RecorderDeclined { get; set; }

        /// <summary>
        ///     The approver decided that the people on the meeting are not told (an investigation)
        /// </summary>
        public bool Confidential { get; set; }

        /// <summary>
        ///     The named approver opened it for themself: no second person decided, so the reason is the whole record
        /// </summary>
        public bool Own { get; set; }

        public string? DecidedByEmployee { get; set; }

        public DateTimeOffset? DecidedAt { get; set; }

        public DateTimeOffset? AccessUntil { get; set; }

        public bool Opens(string participantId, DateTimeOffset now)
        {
            return Status == RecordingAccessStatus.Approved && RequestedBy == participantId && AccessUntil > now;
        }
    }

    /// <summary>
    ///     Who an organization named to decide escalated requests for its recordings. One person.
    /// </summary>
    public class RecordingAccessPolicy
    {
        /// <summary>
        ///     The application and its organization, as on <see cref="ConferenceRecording.HrmOwner" />
        /// </summary>
        public string Id { get; set; } = "";

        public string? ApproverEmployee { get; set; }

        public string? SetByEmployee { get; set; }

        public DateTimeOffset SetAt { get; set; }
    }
}
