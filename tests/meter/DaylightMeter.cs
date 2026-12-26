#if DAYLIGHT_METER_TEST
// mcs -define:DAYLIGHT_METER_TEST AdaptiveMeter.cs tests/meter/DaylightMeter.cs -out:/tmp/Daylight.exe && mono /tmp/Daylight.exe
using System;
using System.IO;
using Radiance;

class DaylightMeter
{
    static void Main(string[] paths)
    {
        if(SkyAdaptation.LimitedGain(4,1,5)!=1 || SkyAdaptation.LimitedGain(4,4,5)!=4 ||
           SkyAdaptation.LimitedGain(.125f,1,4)!=.5f || SkyAdaptation.LimitedGain(.125f,1)!=.125f ||
           SkyAdaptation.LimitedGain(.5f,.75f,4)!=.75f || SkyAdaptation.LimitedGain(0,1)!=0)
            throw new Exception("Scene gain limit");
        var m=new AdaptiveMeter();
        foreach(int radius in new[]{0,2,4,6,8,10,12})
        {
            m.Begin(64);
            for(int y=-32;y<32;y++) for(int x=-32;x<32;x++)
                m.Add((y+32)*64+x+32,x*x+y*y<radius*radius ? 1.6f : .16f);
            float old=m.Read(.5f), day=m.Read(.5f,1);
            Console.WriteLine("radius {0} old={1:F3} day={2:F3}",radius,old,day);
            if(radius==0 && Math.Abs(day-.16)>.00001) throw new Exception("uniform");
            if(radius<=6 && day>.25f) throw new Exception("small highlight dominates");
            if(day>old || day<=0 || Math.Abs((old+day)/2-m.Read(.5f,.5f))>.0001)
                throw new Exception("blend");
        }
        foreach(var path in paths)
        {
            m.Begin(64);
            using(var file=new BinaryReader(File.OpenRead(path)))
                for(int i=0;i<4096;i++) m.Add(i,file.ReadSingle());
            Console.WriteLine("{0} old={1:F4} day={2:F4}",path,m.Read(.5f),m.Read(.5f,1));
        }
    }
}
#endif
