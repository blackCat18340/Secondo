using System.Buffers.Binary;

namespace ScreenBridge.Protocol;

public enum TouchpadFeedback : byte
{
    None = 0,
    Click = 1,
    Drag = 2,
    Gesture = 3,
}

public readonly record struct TouchpadContact(
    byte Id,
    bool Confidence,
    ushort X,
    ushort Y,
    byte Width,
    byte Height,
    ushort Pressure);

public sealed record TouchpadContactFrame(
    TouchAction Action,
    byte ChangedContactId,
    ushort ScanTime,
    IReadOnlyList<TouchpadContact> Contacts)
{
    public const byte NoContact = byte.MaxValue;
    public const int MaximumContacts = 5;
    private const int HeaderSize = 6;
    private const int ContactSize = 10;

    public static TouchpadContactFrame Parse(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < HeaderSize)
        {
            throw new InvalidDataException(
                "Touchpad contact frame header is incomplete.");
        }

        TouchAction action = (TouchAction)payload[0];
        if (!Enum.IsDefined(action))
        {
            throw new InvalidDataException(
                "Touchpad contact frame action is invalid.");
        }

        byte changedContactId = payload[1];
        ushort scanTime =
            BinaryPrimitives.ReadUInt16LittleEndian(payload[2..]);
        int contactCount = payload[4];
        if (payload[5] != 0
            || contactCount > MaximumContacts
            || payload.Length != HeaderSize + contactCount * ContactSize)
        {
            throw new InvalidDataException(
                "Touchpad contact frame size is invalid.");
        }

        var contacts = new TouchpadContact[contactCount];
        var contactIds = new HashSet<byte>();
        for (int index = 0; index < contactCount; index++)
        {
            int offset = HeaderSize + index * ContactSize;
            byte id = payload[offset];
            byte flags = payload[offset + 1];
            if (id >= MaximumContacts || !contactIds.Add(id))
            {
                throw new InvalidDataException(
                    "Touchpad contact ID is invalid.");
            }
            if ((flags & ~0x01) != 0)
            {
                throw new InvalidDataException(
                    "Touchpad contact flags are invalid.");
            }

            ushort pressure = BinaryPrimitives.ReadUInt16LittleEndian(
                payload[(offset + 8)..]);
            if (pressure > 1024)
            {
                throw new InvalidDataException(
                    "Touchpad contact pressure is invalid.");
            }

            contacts[index] = new TouchpadContact(
                id,
                (flags & 0x01) != 0,
                BinaryPrimitives.ReadUInt16LittleEndian(
                    payload[(offset + 2)..]),
                BinaryPrimitives.ReadUInt16LittleEndian(
                    payload[(offset + 4)..]),
                payload[offset + 6],
                payload[offset + 7],
                pressure);
        }

        if (action is TouchAction.Down or TouchAction.Up
            && !contactIds.Contains(changedContactId))
        {
            throw new InvalidDataException(
                "Touchpad contact frame does not contain its changed "
                + "contact.");
        }
        if (action is TouchAction.Move or TouchAction.Cancel
            && changedContactId != NoContact)
        {
            throw new InvalidDataException(
                "Touchpad contact frame has an unexpected changed "
                + "contact.");
        }
        if (action == TouchAction.Cancel && contactCount != 0)
        {
            throw new InvalidDataException(
                "Touchpad cancel frame contains contacts.");
        }

        return new TouchpadContactFrame(
            action,
            changedContactId,
            scanTime,
            contacts);
    }
}
