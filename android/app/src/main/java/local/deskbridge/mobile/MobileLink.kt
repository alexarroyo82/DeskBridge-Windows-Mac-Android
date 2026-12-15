package local.deskbridge.mobile

import android.os.SystemClock
import org.json.JSONObject
import java.io.DataInputStream
import java.io.DataOutputStream
import java.util.UUID
import java.util.concurrent.ArrayBlockingQueue
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import javax.net.ssl.SSLSocket

data class HostStatus(val connected: Boolean=false,val enabled: Boolean=false,val count: Int=0,val target: String="",val route: Long=0,val unicode: Boolean=false,val detail: String="Disconnected",val busy: Boolean=false)
private data class Pending(val value: JSONObject,val queued: Long)

class MobileLink(private val socket: SSLSocket,private val identity: String,private val offer: (String,Int,String)->Unit={_,_,_->},private val update: (HostStatus)->Unit) : AutoCloseable {
    private val closed=AtomicBoolean(false)
    private val queue=ArrayBlockingQueue<Pending>(128)
    @Volatile private var lease=""
    @Volatile private var ticket=0L
    @Volatile private var ticketTime=0L
    @Volatile var status=HostStatus();private set
    @Volatile var pickerSupported=false; private set
    @Volatile var pickerParked=false; private set
    @Volatile private var suppressInput=false
    private var resuming=false
    @Synchronized fun picker(park:Boolean):Boolean{
        if(closed.get()||!status.connected||!pickerSupported||(!park&&!pickerParked))return false
        suppressInput=true;resuming=!park
        val request=JSONObject().put("Kind","mobile-picker").put("Down",park)
        if(queue.offer(Pending(request,SystemClock.elapsedRealtime())))return true
        close();return false
    }
    @Synchronized private fun pickerStatus(flags:Int){
        pickerSupported=flags and 4!=0
        pickerParked=flags and 8!=0
        if(resuming&&!pickerParked){suppressInput=false;resuming=false}
    }
    @Synchronized fun send(p: JSONObject): Boolean {
        if(suppressInput)return false
        if(closed.get()||!status.connected||!status.enabled)return false
        if(!p.has("Route"))p.put("Route",status.route)
        if(!queue.offer(Pending(p,SystemClock.elapsedRealtime()))){close();return false}
        return true
    }
    fun run() {
        var received=0L;var welcomed=false;var introduced=false;var notice="";var noticeUntil=0L
        val writer=Thread({
            try {
                val output=DataOutputStream(socket.outputStream);var sequence=0L;var heartbeat=0L
                while(!closed.get()) {
                    val item=queue.poll(100,TimeUnit.MILLISECONDS);val now=SystemClock.elapsedRealtime()
                    if(lease.isEmpty())continue
                    if(now-ticketTime>1200)error("Host freshness lease expired")
                    val packet=if(item!=null){require(now-item.queued<300){"Input queue expired"};item.value}else if(now-heartbeat>=500)JSONObject().put("Kind","ping") else continue
                    packet.put("Session",lease).put("Sequence",++sequence).put("Revision",ticket)
                    Wire.write(output,packet);heartbeat=now
                }
            }catch(_: Exception){close()}
        },"DeskBridgeMobileWriter")
        writer.start()
        try {
            val input=DataInputStream(socket.inputStream)
            while(!closed.get()) {
                val p=Wire.read(input);val seq=p.getLong("Sequence");require(seq>received){"Stale Host message"};received=seq
                when(p.getString("Kind")) {
                    "mobile-welcome","mobile-status" -> {
                        val token=p.getString("Session");UUID.fromString(token)
                        if(welcomed)require(token==lease){"Host lease changed"}
                        lease=token;ticket=p.getLong("Revision");ticketTime=SystemClock.elapsedRealtime()
                        val count=p.getInt("Code");require(count in 0..15)
                        if(!welcomed){welcomed=true;require(queue.offer(Pending(JSONObject().put("Kind","mobile-hello").put("Id",identity).put("Code",1).put("FilesVersion",1).put("Flags",4),ticketTime)))}
                        else introduced=true
                        val flags=p.optInt("Flags");pickerStatus(flags)
                        status=HostStatus(introduced,p.getBoolean("Down"),count,p.getString("Text"),p.getString("Id").toLong(),p.optInt("Data")==1,if(SystemClock.elapsedRealtime()<noticeUntil)notice else if(flags and 1!=0)"Delivery in progress; application acceptance unverified" else if(flags and 2!=0)"Action incomplete — check Host status/recovery" else if(introduced)"Connected" else "Authenticating",busy=flags and 1!=0)
                        update(status)
                    }
                    "mobile-pool-offer" -> {require(introduced && p.getString("Session")==lease);offer(socket.inetAddress.hostAddress!!,p.optInt("Code"),p.optString("Text",""))}
                    "mobile-ack" -> if(p.optString("Text").isNotBlank()){notice=p.optString("Text").take(200);noticeUntil=SystemClock.elapsedRealtime()+8000;update(status.copy(detail=notice))}
                    "ping" -> require(p.optString("Session")==lease)
                    else -> error("Unsupported Host controller response")
                }
            }
        }finally{close();writer.interrupt();writer.join(500)}
    }
    override fun close(){if(closed.compareAndSet(false,true)){queue.clear();try{socket.close()}catch(_: Exception){}}}
}
