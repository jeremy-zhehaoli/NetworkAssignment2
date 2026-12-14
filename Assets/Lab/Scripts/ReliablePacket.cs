using System.IO;

public static class ReliablePacket
{
    public static byte[] Wrap(byte[] payload,DeliveryNotificationManager delivery,out int sequence)
    {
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

        if (packet == null || packet.Length < 6)
            return false;

        int headerSize = packet[4] != 0 ? 10 : 5;

        if (packet.Length <= headerSize)
            return false;

        bool needsAck = packet[headerSize] != (byte)MsgType.AckOnly;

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