package local.deskbridge.mobile

import org.junit.Assert.*
import org.junit.Test

class TrackpadTest {
    private class Output:PadOutput {
        val events=mutableListOf<String>();var x=0.0;var y=0.0
        val scrolls=mutableListOf<Pair<Boolean,Int>>()
        override fun move(x:Double,y:Double){this.x+=x;this.y+=y;events+="move"}
        override fun button(down:Boolean){events+=if(down)"down" else "up"}
        override fun click(){events+="click"}
        override fun scroll(horizontal:Boolean,delta:Int){events+=if(horizontal)"horizontal" else "vertical";scrolls+=horizontal to delta}
    }
    @Test fun tapOnce(){val o=Output();val g=Trackpad(o);g.start(Finger(1,10.0,10.0),0);g.sample(emptyList(),100);g.cancel();assertEquals(listOf("click"),o.events)}
    @Test fun movementNeverClicks(){val o=Output();val g=Trackpad(o);g.start(Finger(1,0.0,0.0),0);g.sample(listOf(Finger(1,20.0,10.0)),30);g.sample(emptyList(),100);assertEquals(listOf("move"),o.events);assertTrue(o.x>20)}
    @Test fun longPressDragCleansOnce(){val o=Output();val g=Trackpad(o);g.start(Finger(1,0.0,0.0),0);g.tick(550);g.sample(listOf(Finger(1,4.0,0.0)),600);g.cancel();g.cancel();assertEquals(listOf("down","move","up"),o.events)}
    @Test fun twoFingerScrollNeverClicks(){val o=Output();val g=Trackpad(o);g.start(Finger(1,0.0,0.0),0);g.sample(listOf(Finger(1,0.0,0.0),Finger(2,10.0,0.0)),20);g.sample(listOf(Finger(1,10.0,10.0),Finger(2,20.0,10.0)),40);g.sample(listOf(Finger(1,10.0,10.0)),60);g.sample(emptyList(),80);assertEquals(listOf("horizontal","vertical"),o.events)}
    @Test fun secondFingerTerminatesDrag(){val o=Output();val g=Trackpad(o);g.start(Finger(1,0.0,0.0),0);g.tick(600);g.sample(listOf(Finger(1,0.0,0.0),Finger(2,10.0,0.0)),620);g.sample(emptyList(),650);assertEquals(listOf("down","up"),o.events)}
    @Test fun cancelPendingDoesNotClick(){val o=Output();val g=Trackpad(o);g.start(Finger(1,0.0,0.0),0);g.cancel();g.sample(emptyList(),100);assertTrue(o.events.isEmpty())}
    @Test fun fractionalMovementPreserved(){val o=Output();val g=Trackpad(o,0.0);g.start(Finger(1,0.0,0.0),0);g.sample(listOf(Finger(1,0.25,0.25)),30);assertTrue(o.x>0&&o.x<1)}
    @Test fun noPointerTeleportOnFingerReplacement(){val o=Output();val g=Trackpad(o);g.start(Finger(1,0.0,0.0),0);g.sample(listOf(Finger(2,100.0,100.0)),40);assertTrue(o.events.isEmpty())}
    @Test fun sensitivityChangesScale(){val a=Output();val b=Output();val g=Trackpad(a);val h=Trackpad(b);h.sensitivity=2.0;for(p in listOf(g,h)){p.start(Finger(1,0.0,0.0),0);p.sample(listOf(Finger(1,10.0,0.0)),20)};assertEquals(a.x*2,b.x,0.00001)}
    private fun scroll(speed:Double=4.0,pointer:Double=1.5):Output {val o=Output();val g=Trackpad(o);g.scrollSensitivity=speed;g.sensitivity=pointer;g.start(Finger(1,0.0,0.0),0);g.sample(listOf(Finger(1,0.0,0.0),Finger(2,10.0,0.0)),10);g.sample(listOf(Finger(1,10.0,10.0),Finger(2,20.0,10.0)),30);g.sample(emptyList(),50);return o}
    @Test fun defaultScrollIsFourTimesOldSpeed(){val old=scroll(1.0);val new=scroll();assertEquals(old.scrolls.map{it.second*4},new.scrolls.map{it.second});assertEquals(listOf(120,-120),new.scrolls.map{it.second})}
    @Test fun pointerSensitivityDoesNotChangeScroll(){assertEquals(scroll(pointer=.5).scrolls,scroll(pointer=3.0).scrolls)}
    @Test fun scrollSensitivityChangesBothAxes(){assertEquals(scroll(2.0).scrolls.map{it.second*2},scroll(4.0).scrolls.map{it.second})}
    @Test fun stripHasIndependentSensitivity(){val o=Output();val g=Trackpad(o);g.scrollSensitivity=12.0;g.stripSensitivity=2.0;g.start(Finger(1,190.0,0.0),0,true);g.sample(listOf(Finger(1,190.0,10.0)),20);assertEquals(listOf(false to -60),o.scrolls);assertEquals(0.0,o.x,.001)}
    @Test fun stripTapDoesNotClick(){val o=Output();val g=Trackpad(o);g.start(Finger(1,190.0,0.0),0,true);g.sample(emptyList(),100);assertTrue(o.events.isEmpty())}
    @Test fun stripLongPressNeverDrags(){val o=Output();val g=Trackpad(o);g.start(Finger(1,190.0,0.0),0,true);g.tick(1000);g.sample(emptyList(),1100);assertTrue(o.events.isEmpty())}
    @Test fun stripIgnoresHorizontalMotion(){val o=Output();val g=Trackpad(o);g.start(Finger(1,190.0,10.0),0,true);g.sample(listOf(Finger(1,10.0,10.0)),20);g.sample(emptyList(),40);assertTrue(o.events.isEmpty())}
    @Test fun stripGestureStaysScrollAfterLeavingStrip(){val o=Output();val g=Trackpad(o);g.start(Finger(1,190.0,10.0),0,true);g.sample(listOf(Finger(1,20.0,20.0)),20);g.sample(emptyList(),40);assertEquals(listOf("vertical"),o.events)}
    @Test fun outsideGestureStaysPointerWhenCrossingIntoStrip(){val o=Output();val g=Trackpad(o);g.start(Finger(1,100.0,10.0),0);g.sample(listOf(Finger(1,190.0,10.0)),20);g.sample(emptyList(),40);assertEquals(listOf("move"),o.events)}
    @Test fun outsideDragStaysDragWhenCrossingStrip(){val o=Output();val g=Trackpad(o);g.start(Finger(1,100.0,10.0),0);g.tick(550);g.sample(listOf(Finger(1,190.0,10.0)),600);g.sample(emptyList(),650);assertEquals(listOf("down","move","up"),o.events)}
    @Test fun stripHitUsesActualWindowWidth(){for(w in listOf(320.0,840.0)){assertFalse(ScrollStrip.hit(w-49,w,true));assertTrue(ScrollStrip.hit(w-47,w,true));assertFalse(ScrollStrip.hit(w-10,w,false));assertFalse(ScrollStrip.hit(w+1,w,true))}}
    @Test fun fractionalScrollIsAccumulated(){val o=Output();val g=Trackpad(o);g.stripSensitivity=.25;g.start(Finger(1,190.0,0.0),0,true);for(i in 1..20)g.sample(listOf(Finger(1,190.0,i*.1)),i*20L);g.sample(emptyList(),500);assertEquals(-1,o.scrolls.sumOf{it.second})}
    @Test fun highRateScrollIsCoalescedAndBounded(){val o=Output();val g=Trackpad(o);g.start(Finger(1,190.0,0.0),0,true);for(i in 1..1000)g.sample(listOf(Finger(1,190.0,i.toDouble())),i.toLong());g.sample(emptyList(),1001);assertTrue(o.scrolls.size<=64);assertTrue(o.scrolls.all{kotlin.math.abs(it.second)<=1200});assertFalse(o.events.contains("click"))}
    @Test fun hugeScrollDeltasStayWithinExistingHostProtocol(){val o=Output();val g=Trackpad(o);g.start(Finger(1,190.0,0.0),0,true);g.sample(listOf(Finger(1,190.0,100000.0)),20);g.sample(emptyList(),40);assertTrue(o.scrolls.all{kotlin.math.abs(it.second)<=1200});assertTrue(o.scrolls.size<=2)}
    @Test fun cancelDiscardsUnsentScroll(){val o=Output();val g=Trackpad(o);g.start(Finger(1,190.0,0.0),0,true);g.sample(listOf(Finger(1,190.0,1.0)),20);g.sample(listOf(Finger(1,190.0,2.0)),21);val n=o.events.size;g.cancel();g.sample(emptyList(),40);assertEquals(n,o.events.size)}
    @Test fun stripPrimaryFingerReplacementDoesNotJump(){val o=Output();val g=Trackpad(o);g.start(Finger(1,190.0,0.0),0,true);g.sample(listOf(Finger(2,190.0,400.0)),20);g.sample(listOf(Finger(2,190.0,800.0)),40);g.sample(emptyList(),60);assertTrue(o.events.isEmpty())}
    @Test fun pointerOrderDoesNotCreateScrollJump(){val o=Output();val g=Trackpad(o);g.start(Finger(1,0.0,0.0),0);g.sample(listOf(Finger(1,0.0,0.0),Finger(2,10.0,0.0)),20);g.sample(listOf(Finger(2,10.0,0.0),Finger(1,0.0,0.0)),40);g.sample(emptyList(),60);assertTrue(o.events.isEmpty())}
}
