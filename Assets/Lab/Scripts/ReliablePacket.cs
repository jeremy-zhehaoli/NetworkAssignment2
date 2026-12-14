using System.IO;

public static class ReliablePacket
{
    public static byte[] Wrap(byte[] payload,DeliveryNotificationManager delivery,out int sequence)
    {
        if (payload == null || payload.Length == 0)
        {
            throw new System.ArgumentException("UDP payload cannot be empty.");
        }

        if (delivery == null)
        {
            throw new System.ArgumentNullException(nameof(delivery));
        }

        using (MemoryStream stream = new MemoryStream())
        using (BinaryWriter writer = new BinaryWriter(stream))
        {
            bool needsAck = payload[0] != (byte)MsgType.AckOnly;

            sequence = delivery.WriteSequenceNumber(writer, needsAck);

            delivery.WritePendingAcks(writer);

            writer.Write(payload);

            return stream.ToArray();
        }
    }

    public static bool TryUnwrap(byte[] packet,DeliveryNotificationManager delivery,out byte[] payload)
    {
        payload = null;

        if (delivery == null || packet == null || packet.Length < 6)
            return false;

        if (packet[4] != 0 && packet[4] != 1)
            return false;

        int headerSize = packet[4] == 1 ? 10 : 5;

        if (packet.Length <= headerSize)
            return false;

        int sequence = System.BitConverter.ToInt32(packet, 0);

        if (sequence < 0 || sequence == int.MaxValue)
            return false;

        if (packet[4] == 1)
        {
            int ackStart = System.BitConverter.ToInt32(packet, 5);

            int ackCount = packet[9];

            if (ackStart < 0 || ackCount == 0 || ackStart > int.MaxValue - ackCount)
                return false;
        }

        MsgType type = (MsgType)packet[headerSize];

        if (!System.Enum.IsDefined(typeof(MsgType), type))
            return false;

        bool needsAck = type != MsgType.AckOnly;

        if (!needsAck && packet.Length != headerSize + 1)
            return false;

        if (type == MsgType.Events || type == MsgType.Input || type == MsgType.ReliableReplication)
        {
            if (!ReliableChannel.ValidatePacket(packet, headerSize))
                return false;
        }

        using (MemoryStream stream = new MemoryStream(packet))

        using (BinaryReader reader = new BinaryReader(stream))
        {
            bool accepted = delivery.ProcessSequenceNumber(reader, needsAck);

            delivery.ProcessAcks(reader);

            if (!accepted)
                return false;

            payload = reader.ReadBytes((int)(stream.Length - stream.Position));

            return true;
        }
    }
}