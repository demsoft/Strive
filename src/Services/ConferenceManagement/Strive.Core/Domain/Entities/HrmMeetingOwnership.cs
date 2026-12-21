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
        public string[] Participants { get; set; } = Array.Empty<string>();
    }
}
