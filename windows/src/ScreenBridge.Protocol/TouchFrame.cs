using System.Buffers.Binary;

namespace ScreenBridge.Protocol;

public enum TouchAction : byte
{
    Down = 0,
    Move = 1,
    Up = 2,
    Cancel = 3,
}

public readonly record struct TouchContact(
    byte Id,
    ushort X,
    ushort Y,
    ushort Pressure);

public sealed record TouchFrame(
    TouchAction Action,
    byte ChangedContactId,
    IReadOnlyList<TouchContact> Contacts)
{
    public const byte NoContact = byte.MaxValue;
    public const int MaximumContacts = 10;
    private const int HeaderSize = 4;
    private const int ContactSize = 8;

    public static TouchFrame Parse(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < HeaderSize)
        {
            throw new InvalidDataException("Touch frame header is incomplete.");
        }

        TouchAction action = (TouchAction)payload[0];
        if (!Enum.IsDefined(action))
        {
            throw new InvalidDataException("Touch frame action is invalid.");
        }

        byte changedContactId = payload[1];
        int contactCount =
            BinaryPrimitives.ReadUInt16LittleEndian(payload[2..]);
        if (contactCount > MaximumContacts
            || payload.Length != HeaderSize + contactCount * ContactSize)
        {
            throw new InvalidDataException("Touch frame size is invalid.");
        }

        var contacts = new TouchContact[contactCount];
        var contactIds = new HashSet<byte>();
        for (int index = 0; index < contactCount; index++)
        {
            int offset = HeaderSize + index * ContactSize;
            byte id = payload[offset];
            if (!contactIds.Add(id))
            {
                throw new InvalidDataException(
                    "Touch frame contains duplicate contact IDs.");
            }

            ushort x = BinaryPrimitives.ReadUInt16LittleEndian(
                payload[(offset + 2)..]);
            ushort y = BinaryPrimitives.ReadUInt16LittleEndian(
                payload[(offset + 4)..]);
            ushort pressure = BinaryPrimitives.ReadUInt16LittleEndian(
                payload[(offset + 6)..]);
            if (pressure > 1024)
            {
                throw new InvalidDataException(
                    "Touch frame pressure is invalid.");
            }
            contacts[index] = new TouchContact(id, x, y, pressure);
        }

        if (action is TouchAction.Down or TouchAction.Up
            && !contactIds.Contains(changedContactId))
        {
            throw new InvalidDataException(
                "Touch frame does not contain its changed contact.");
        }
        if (action is TouchAction.Move or TouchAction.Cancel
            && changedContactId != NoContact)
        {
            throw new InvalidDataException(
                "Touch frame has an unexpected changed contact.");
        }

        return new TouchFrame(action, changedContactId, contacts);
    }
}
