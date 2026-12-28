using System;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    // Map-space choreography. Every visible line comes from native laser contacts.
    internal static class FleetGlobe
    {
        internal const float Radius = 40f;
        // A pulse covers a 5x5 square around the rounded contact cell.
        const float HalfWidth = 2.5f;
        const float Diagonal = 3.54f; // 2.5 * sqrt(2), rounded up.
        const int PulseTicks = 12;

        // Fit the whole seal inside the marked disk. Folding points independently
        // at the border would cut back across the continents and join the stars.
        internal static float Fit(IntVec3 size, IntVec3 target)
        {
            float high = Mathf.Min(Radius, (Math.Min(size.x,size.z)-1)*.5f-HalfWidth);
            if (high < 1f) return 0f;
            var mark = target.ToVector3Shifted().Yto0();
            float low = 0f;
            for (int i=0; i<14; i++)
            {
                float r = i==0 ? high : (high+low)*.5f;
                float spare = FleetAssault.Radius-r-Diagonal;
                if ((Center(size,mark,r)-mark).sqrMagnitude <= spare*spare)
                {
                    if (i==0) return high;
                    low = r;
                }
                else high = r;
            }
            return low;
        }

        static Vector3 Center(IntVec3 size, Vector3 mark, float r)
        {
            float inset = r+HalfWidth+.5f;
            return new Vector3(Mathf.Clamp(mark.x,inset,size.x-inset),0,Mathf.Clamp(mark.z,inset,size.z-inset));
        }

        // Inclusive native pulse numbers. A gap is a real break in the beam,
        // including its damage, debris history and scorch sweep. The four ships
        // ignite on pulse zero and each lands its last stroke on pulse 114.
        static readonly Stroke[][] routes = {
            new[] { Rim(0,47,1), Wing(50,78,-1,true), Wing(81,114,-1,false) },
            new[] { Rim(0,47,-1), Wing(50,78,1,true), Wing(81,114,1,false) },
            new[] {
                // Three spires, Eurasia and the central star.
                new Stroke(0,5,(-8,27.5f),(-8,35.6f)),
                new Stroke(8,14,(0,38.8f),(0,29)),
                new Stroke(17,22,(8,27.5f),(8,35.6f)),
                new Stroke(25,79,(-16,13),(-13,16),(-9,16),(-7,20),(-5,17),
                    (0,18),(-2,21),(3,25),(8,22),(12,22),(17,17),(19,13),
                    (16,13),(16,10),(13,9),(12,4),(9,6),(7,10),(4,10),
                    (1,5),(-2,10),(-6,12),(-10,11),(-12,13),(-16,13)),
                Star(82,114,0,-30.5f,7.6f)
            },
            new[] {
                // Africa, Australia and the flanking stars.
                new Stroke(0,38,(-19,6),(-15,9),(-10,9),(-6,6),(-4,2),(0,2),
                    (-4,-3),(-5,-7),(-9,-11),(-11,-8),(-12,-2),(-17,-1),(-19,2),(-19,6)),
                new Stroke(41,59,(6,-1),(12,-3),(16,-2),(17,-5),(12,-10),
                    (9,-8),(6,-8),(5,-6),(6,-1)),
                Star(62,86,17.5f,-29,5.9f),
                Star(90,114,-17.5f,-29,5.9f)
            }
        };

        static Stroke Rim(int first, int last, int sign)
        {
            var points = new (float,float)[49];
            for (int i=0; i<points.Length; i++)
            {
                float a = i*Mathf.PI/(points.Length-1);
                points[i] = (sign*23.5f*Mathf.Cos(a),5.5f+sign*23.5f*Mathf.Sin(a));
            }
            return new Stroke(first,last,points);
        }

        static Stroke Wing(int first, int last, int side, bool inner)
        {
            // The two strokes of each wing run in opposite directions.
            var points = new (float,float)[25];
            for (int i=0; i<points.Length; i++)
            {
                float t = i/(float)(points.Length-1), u=1-t;
                float x = inner ? u*u*29f + 2*u*t*33.5f + t*t*12f
                                : u*u*13.5f + 2*u*t*37.5f + t*t*37f;
                float z = inner ? u*u*19f - 2*u*t*7f - t*t*19f
                                : -u*u*22.5f - 2*u*t*12f + t*t*14f;
                points[i]=(side*x,z);
            }
            return new Stroke(first,last,points);
        }

        static Stroke Star(int first, int last, float x, float z, float r)
        {
            var points = new (float,float)[11];
            for (int i=0; i<points.Length; i++)
            {
                float a = i*Mathf.PI/5;
                float d = i%2==0 ? r : r*.47f;
                points[i]=(x+d*Mathf.Sin(a),z+d*Mathf.Cos(a));
            }
            return new Stroke(first,last,points);
        }

        // Select debris by cell, not by pulse. Repeated contacts still test
        // actual fuel for ignition, without turning the soil into a grid of fires.
        internal static bool LeaveDebris(IntVec3 cell)
        {
            uint hash=unchecked((uint)cell.x*0x9E3779B9u ^ (uint)cell.z*0x85EBCA6Bu);
            hash^=hash>>16;
            hash=unchecked(hash*0x7FEB352Du);
            return (hash>>27)==0;
        }

        static Stroke At(int slot,int age)
        {
            if ((uint)slot>=routes.Length) return null;
            foreach (var stroke in routes[slot])
                if (age>=stroke.first && (age<=stroke.last || stroke.last==114*PulseTicks)) return stroke;
            return null;
        }
        internal static bool Lit(CallRecord c, int tick) =>
            c.globeRadius<=0f || At(c.orbitSlot, tick-c.startTick)!=null;

        // The last pulse is six ticks before the fuse expires. Hold the ends for
        // those ticks. No frame rate or audio clock participates in guidance.
        internal static Vector3 Point(IntVec3 size, IntVec3 target, float radius, int slot, int age)
        {
            var stroke=At(slot,age);
            if (stroke==null) return Vector3.zero;
            return Center(size,target.ToVector3Shifted(),radius)+stroke.Sample(age)*(radius/Radius);
        }

        internal static bool Guide(CallRecord c, int tick)
        {
            int age=tick-c.startTick;
            var stroke=At(c.orbitSlot,age);
            if (stroke==null) return false;
            c.position=Center(c.map.Size,c.requested.ToVector3Shifted(),c.globeRadius)
                +stroke.Sample(age)*(c.globeRadius/Radius);
            // Reset both ends before the first native collision test. This also
            // handles a save loaded while the beam is off.
            if (c.lastPulseTick<c.startTick+stroke.first) c.lastPosition=c.position;
            return true;
        }

        // Prefix lengths are computed once. Dense corners and long straight
        // segments then consume time in proportion to the ground they cover.
        sealed class Stroke
        {
            internal readonly int first, last;
            readonly Vector3[] points;
            readonly float[] distance;
            internal Stroke(int begin, int end, params (float x,float z)[] control)
            {
                first=begin*PulseTicks;
                last=end*PulseTicks;
                points=new Vector3[control.Length];
                distance=new float[points.Length];
                for (int i=0; i<control.Length; i++)
                {
                    points[i]=new Vector3(control[i].x,0,control[i].z);
                    if (i>0) distance[i]=distance[i-1]+Vector3.Distance(points[i-1],points[i]);
                }
            }
            internal Vector3 Sample(int age)
            {
                float d=distance[distance.Length-1]*Mathf.InverseLerp(first,last,age);
                int i=Array.BinarySearch(distance,d);
                if (i>=0) return points[i];
                i=~i;
                return Vector3.Lerp(points[i-1],points[i],(d-distance[i-1])/(distance[i]-distance[i-1]));
            }
        }
    }
}
