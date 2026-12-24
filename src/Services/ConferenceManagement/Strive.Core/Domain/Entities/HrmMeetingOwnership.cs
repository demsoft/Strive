using System;

namespace Strive.Core.Domain.Entities
{
    public sealed class HrmMeetingOwnership
    {
        /// <summary>Key of the partner application that owns the meeting. Null for HRM, which came first.</summary>
        public string? Partner { get; set; }
        public string Organization { get; set; } = "";
        public string ExternalId { get; set; } = "";
        public DateTimeOffset EndsAt { get; set; }
        /// <summary>A call placed now: the room opens with the first person and nobody stops at the device check.</summary>
        public bool Instant { get; set; }
        public string[] Participants { get; set; } = Array.Empty<string>();
        /// <summary>People from outside the organization, such as a candidate. Only they wait to be let in by a host.</summary>
        public string[] Guests { get; set; } = Array.Empty<string>();
        /// <summary>
        ///     How much of its organization's storage is left for recordings, as the owning application worked it out
        ///     from the organization's one storage total (files and recordings together). Null: not limited here.
        /// </summary>
        public long? RecordingLimitBytes { get; set; }

        /// <summary>What the recordings of one organization are counted under: the partner and its organization.</summary>
        public string RecordingOwner => (Partner ?? "") + ":" + Organization;
    }
}
