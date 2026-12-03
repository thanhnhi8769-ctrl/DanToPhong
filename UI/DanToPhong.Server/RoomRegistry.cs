using System;
using System.Collections.Generic;
using System.Linq;
using DanToPhong.Protocol;

namespace DanToPhong.Server
{
    public static class RoomRegistry
    {
        private sealed class Invite
        {
            public int ToUserId;
            public string RoomCode = string.Empty;
            public string FromName = string.Empty;
            public DateTime Created;
            public bool Delivered;
        }

        private static readonly object Gate = new();
        private static readonly List<Invite> Invites = new();
        private static readonly TimeSpan InviteTtl = TimeSpan.FromMinutes(2);

        private static void PurgeExpiredInvites()
        {
            DateTime now = DateTime.UtcNow;
            Invites.RemoveAll(invite => now - invite.Created > InviteTtl);
        }

        public static bool AddInvite(int toUserId, string code, string fromName)
        {
            lock (Gate)
            {
                PurgeExpiredInvites();
                if (Invites.Any(invite =>
                    invite.ToUserId == toUserId &&
                    invite.RoomCode.Equals(code, StringComparison.OrdinalIgnoreCase) &&
                    invite.FromName == fromName))
                    return true;
                if (Invites.Count(invite => invite.ToUserId == toUserId) >= 5)
                    return false;

                Invites.Add(new Invite
                {
                    ToUserId = toUserId,
                    RoomCode = code.ToUpperInvariant(),
                    FromName = fromName,
                    Created = DateTime.UtcNow
                });
                return true;
            }
        }

        public static List<InviteDto> TakeNewInvites(int userId)
        {
            lock (Gate)
            {
                PurgeExpiredInvites();
                var invites = new List<InviteDto>();
                foreach (Invite invite in Invites.Where(item => item.ToUserId == userId && !item.Delivered))
                {
                    invite.Delivered = true;
                    invites.Add(new InviteDto { RoomCode = invite.RoomCode, FromName = invite.FromName });
                }
                return invites;
            }
        }
    }
}
