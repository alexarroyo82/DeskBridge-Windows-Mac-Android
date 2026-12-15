package local.deskbridge.mobile

import kotlin.math.abs
import kotlin.math.hypot

data class Finger(val id: Long,val x: Double,val y: Double)
interface PadOutput { fun move(x: Double,y: Double);fun button(down: Boolean);fun click();fun scroll(horizontal: Boolean,delta: Int) }

// A single state machine decides tap/move/scroll/drag, shared by UI and JVM tests.
class Trackpad(private val output: PadOutput,private val slop: Double=7.0) {
    private var last=emptyList<Finger>();private var start=Finger(0,0.0,0.0);private var began=0L
    private var mode="idle";private var sx=0.0;private var sy=0.0
    var sensitivity=1.0
    var scrollSensitivity=4.0
    var stripSensitivity=4.0
    private var emittedAt:Long?=null
    val pending get()=mode=="pending"
    val deadline get()=began+550
    fun start(f: Finger,time: Long,inScrollStrip: Boolean=false){cancel();start=f;last=listOf(f);began=time;mode=if(inScrollStrip)"strip" else "pending"}
    fun tick(time: Long){if(pending&&time>=deadline){mode="drag";output.button(true)}}
    fun sample(fingers: List<Finger>,time: Long) {
        if(mode=="idle")return
        if(fingers.isEmpty()) {
            if(mode=="scroll"||mode=="strip"||mode=="strip-ended")flushScroll(time,true)
            if(mode=="pending"&&time-began<550)output.click()
            if(mode=="drag")output.button(false)
            mode="idle";last=emptyList();return
        }
        if(mode=="strip-ended"){last=fingers;return}
        if(mode=="strip") {
            val finger=fingers.firstOrNull{it.id==start.id}
            val before=last.firstOrNull{it.id==start.id}
            if(finger==null||before==null){mode="strip-ended";last=fingers;return}
            sy+=-(finger.y-before.y)*3*stripSensitivity
            flushScroll(time);last=fingers;return
        }
        if(fingers.size>=2) {
            if(mode=="drag")output.button(false)
            val pair=fingers.sortedBy{it.id}.take(2);val previous=last.sortedBy{it.id}.take(2)
            if(mode=="scroll"&&previous.size==2&&pair.map{it.id}==previous.map{it.id}) {
                sx+=(pair.map { it.x }.average()-previous.map { it.x }.average())*3*scrollSensitivity
                sy-=(pair.map { it.y }.average()-previous.map { it.y }.average())*3*scrollSensitivity
                flushScroll(time)
            }
            mode="scroll";last=fingers;return
        }
        if(mode=="scroll"){last=fingers;return} // no phantom click after second finger lifts
        val finger=fingers[0];val before=last.firstOrNull { it.id==finger.id }
        if(before==null){cancel();return}
        if(pending&&hypot(finger.x-start.x,finger.y-start.y)>slop)mode="move"
        if(mode=="move"||mode=="drag") {
            val dx=finger.x-before.x;val dy=finger.y-before.y
            val acceleration=(1.0+hypot(dx,dy)/60.0).coerceAtMost(1.6)
            if(abs(dx)+abs(dy)>0)output.move(dx*sensitivity*acceleration,dy*sensitivity*acceleration)
        }
        last=fingers
    }
    // At most one batch per 16 ms (two axes), plus a final bounded flush. Keep
    // sub-unit deltas, but never build an inertial/backlogged scroll after lift.
    private fun flushScroll(time: Long,force: Boolean=false) {
        sx=sx.coerceIn(-2400.0,2400.0);sy=sy.coerceIn(-2400.0,2400.0)
        if(!force&&emittedAt?.let{time-it<16}==true)return
        val x=sx.coerceIn(-1200.0,1200.0).toInt();val y=sy.coerceIn(-1200.0,1200.0).toInt()
        sx-=x;sy-=y
        if(x!=0)output.scroll(true,x);if(y!=0)output.scroll(false,y)
        if(x!=0||y!=0)emittedAt=time
    }
    fun cancel(){if(mode=="drag")output.button(false);mode="idle";last=emptyList();sx=0.0;sy=0.0;emittedAt=null}
}
