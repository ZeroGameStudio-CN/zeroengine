using System;
using NUnit.Framework;

namespace ZeroEngine.World.Navigation.Tests
{
    public sealed class PassageBodyTests
    {
        [Test]
        public void TurningShouldersAndBothEndsAreSweptAndACarrierCannotSqueeze()
        {
            var body=new PassageBody(1.9f,.18f,.088f,.6f,90);
            var from=new PassageKnot(0,0,0);
            var to=new PassageKnot(1,0,0);
            bool Free(float a,float b,float x,float z,float r,float h)=>
                Math.Abs(z)+r<.201f && Math.Abs(b)+r<.201f && h>=1.9f;
            Assert.True(body.Sweep(from,to,true,true,Free));
            Assert.False(body.Sweep(from,to,false,true,Free));
            Assert.False(body.Sweep(from,to,true,false,Free));
            Assert.False(body.Sweep(from,new PassageKnot(1,0,180),true,true,Free));
            Assert.GreaterOrEqual(body.Ticks(from,to,1.7f,20),33);
            Assert.AreEqual(40,body.Ticks(from,new PassageKnot(0,0,180),1.7f,20));
        }
    }
}
