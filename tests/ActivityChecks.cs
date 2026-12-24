using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using ACEDive.Speech;

internal static partial class Tests
{
    // Use a flat mock detector score to isolate the audio-only recovery path.
    static void ActivityReplay(string directory)
    {
        int total=0,once=0;
        foreach (var path in Directory.EnumerateFiles(directory,"probe_*.wav").OrderBy(f=>f))
        {
            int starts=0,sent=0;
            var gate=new Segments(()=>starts++,_=>sent++,()=>{},()=>{});
            for (int i=0;i<600;i++) gate.Push(new short[Segments.Frame],0);
            Wave.Replay(path,frame=>gate.Push(frame,0),default);
            Console.WriteLine($"{Path.GetFileName(path)} started={starts} sent={sent}");
            if (starts==1 && sent==1) once++;
            total++;
        }
        Console.WriteLine($"Audio-only onset: {once}/{total}");
    }

    static void ActivityChecks()
    {
        int starts=0,sent=0,resets=0;
        var gate=new Segments(()=>starts++,_=>sent++,()=>resets++,()=>{});
        var rng=new Random(755);
        short[] Frame(int f,int amplitude,int noise,int offset,bool harmonics=false)
        {
            var block=new short[Segments.Frame];
            for(int i=0;i<block.Length;i++)
            {
                double phase=(offset+i)*f*2*Math.PI/Segments.Rate;
                double value=Math.Sin(phase)+(harmonics?.6*Math.Sin(2*phase)+.36*Math.Sin(3*phase):0);
                block[i]=(short)(value*amplitude+rng.Next(-noise,noise+1));
            }
            return block;
        }
        for(int i=0;i<10000;i++) gate.Push(Frame(60,220,25,i*Segments.Frame),.01f);
        Check(starts==0 && resets>0,"long idle refresh without a spurious onset");
        for (int i=0;i<45;i++) gate.Push(Frame(250,800,0,i*Segments.Frame),0);
        for (int i=0;i<200;i++) gate.Push(Frame(0,0,40,0),0);
        var impulse=new short[Segments.Frame];
        impulse[0]=32767;
        for (int i=0;i<18;i++) gate.Push(impulse,0);
        Check(starts==0,"steady pure tone, noise and repeated isolated clicks ignored");
        for (int j=0;j<2;j++)
        {
            for(int i=0;i<300;i++) gate.Push(Frame(0,0,70,0),.01f);
            for(int i=0;i<20;i++) gate.Push(Frame(150+i*3,900,60,0,true),.01f);
            for(int i=0;i<20;i++) gate.Push(Frame(0,0,70,0),.01f);
            Check(starts==j+1 && sent==j+1,"new utterance after missed primary scores and long idle");
        }

        var messages=new List<string>();
        var monitor=new InputMonitor(messages.Add);
        var fan=Enumerable.Repeat((short)500,512).ToArray();
        var loud=Enumerable.Repeat((short)2000,512).ToArray();
        for(int i=0;i<800;i++) monitor.Add(fan);
        for(int i=0;i<20;i++) monitor.Add(loud);
        for(int i=0;i<24;i++) monitor.Add(fan);
        Check(messages.Count(x=>x=="NO_VOICE")==1,"stable fan does not mask a later unmatched speech burst");
    }
}
