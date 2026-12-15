using Lab9;
using System.IO;
using UnityEngine;
public class NetObject : MonoBehaviour
{
    public int id;            
    public byte prefabType;
    public bool isMine;
    bool m_receivedFirstState;
    public Vector3 pos;
    public int readTick;                                  
    public Interpolation interpolation = new Interpolation();
    public virtual void Write(BinaryWriter w)
    {
        Vector3 position = transform.position;
        Vector3 rotation = transform.eulerAngles;

        w.Write(position.x);
        w.Write(position.y);
        w.Write(position.z);

        w.Write(rotation.x);
        w.Write(rotation.y);
        w.Write(rotation.z);
    }

    public virtual void Read(BinaryReader r)
    {
        pos = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        Quaternion rot = Quaternion.Euler(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());

        if (!m_receivedFirstState)                        
        {
            m_receivedFirstState = true;
            transform.position = pos;
            transform.rotation = rot;
        }
        if (isMine) return; //Reconcile                                
        interpolation.Add(readTick, pos);
        transform.rotation = rot;
    }
}

