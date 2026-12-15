package local.deskbridge.mobile

import android.os.SystemClock
import android.util.Base64
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asStateFlow
import org.json.JSONObject
import java.io.*
import java.net.Socket
import java.util.UUID
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicReference
import javax.net.ssl.SSLSocket

// Authority exists only in this authenticated controller generation. File sockets
// have their own reader, heartbeat and cancellation; none write to the input queue.
class FileAccess {
    private var grant: Pairing?=null
    private var active: FileOperation?=null
    private val revision=MutableStateFlow(0L)
    val changes=revision.asStateFlow()
    val allowed get()=synchronized(this){grant!=null}
    @Synchronized fun clear(){grant=null;active?.cancel();active=null;revision.value++}
    @Synchronized fun replace(pair: Pairing,address:String,port:Int,code:String,current:()->Boolean){
        if(!current())return
        clear()
        if(port==0)return
        require(port in 1024..65535&&Pairing.parse(code).second==Pairing.parse(pair.code).second)
        grant=Pairing(address,port,code,pair.identity)
        revision.value++
    }
    @Synchronized internal fun acquire():FileOperation {
        check(active==null){"File operation already running"}
        return FileOperation(checkNotNull(grant){"Allow Android in Host Shared Files"}).also{active=it}
    }
    @Synchronized internal fun release(op:FileOperation){op.cancel();if(active===op)active=null}
}

internal class FileOperation(private val config:Pairing){
    private val cancelled=AtomicBoolean(false)
    private val transport=AtomicReference<Socket?>()
    fun checkActive(){check(!cancelled.get()){"Transfer cancelled"}}
    fun cancel(){
        cancelled.set(true)
        // TLS shutdown may perform I/O. Close the underlying TCP socket off the input/UI thread.
        transport.getAndSet(null)?.let{raw->Thread({runCatching{raw.close()}},"DeskBridgeFileClose").start()}
    }
    fun connect():PoolChannel {
        checkActive()
        var first=true
        val tls=Wire.connect(config){ socket->
            if(first){transport.set(socket);first=false}
            if(cancelled.get()){socket.close();error("File access retired")}
        }
        checkActive()
        return PoolChannel(tls,::checkActive)
    }
}

internal class PoolEntry(val id:Long,val name:String,val folder:Boolean,val size:Long,val hash:String)
internal class PoolChannel(private val tls:SSLSocket,private val current:()->Unit):AutoCloseable {
    private val input=DataInputStream(tls.inputStream)
    private val output=DataOutputStream(tls.outputStream)
    private val closed=AtomicBoolean(false)
    private var sent=0L
    private var received=0L
    @Synchronized private fun send(p:JSONObject){
        current();Wire.write(output,p.put("Sequence",++sent),160*1024)
    }
    private val heartbeat=Thread({
        try{
            while(!closed.get()){Thread.sleep(300);if(!closed.get())send(JSONObject().put("Kind","ping"))}
        }catch(_:Exception){if(!closed.get())runCatching{tls.close()}}
    },"DeskBridgeFileHeartbeat").apply{isDaemon=true;start()}
    override fun close(){closed.set(true);heartbeat.interrupt();runCatching{tls.close()}}
    fun call(op:String,params:JSONObject=JSONObject(),data:ByteArray?=null):Pair<JSONObject,ByteArray?> {
        val id=UUID.randomUUID().toString()
        val request=JSONObject().put("Kind","pool-query").put("Id",id).put("Text",params.put("Op",op).toString())
        if(data!=null)request.put("Payload",Base64.encodeToString(data,Base64.NO_WRAP))
        send(request)
        val deadline=SystemClock.elapsedRealtime()+if(op=="clear"||op=="remove")300000 else 30000
        while(SystemClock.elapsedRealtime()<deadline){
            current()
            val reply=Wire.read(input,160*1024)
            val seq=reply.getLong("Sequence");require(seq>received);received=seq
            if(reply.getString("Kind")=="ping")continue
            require(reply.getString("Kind")=="pool-reply" && reply.getString("Id")==id)
            val body=JSONObject(reply.getString("Text"))
            check(body.optString("Error").isEmpty()){"Host rejected the operation. Check capacity, file name and permission."}
            return body to if(reply.isNull("Payload"))null else Base64.decode(reply.getString("Payload"),Base64.DEFAULT)
        }
        error("File operation timed out")
    }
    fun list(parent:Long,after:Long=0):List<PoolEntry>{
        val result=mutableListOf<PoolEntry>()
        var cursor=after
        run {
            val rows=call("list",JSONObject().put("Parent",parent).put("Offset",cursor)).first.getJSONArray("Items")
            require(rows.length()<=32)
            for(i in 0 until rows.length()){
                val item=rows.getJSONObject(i)
                val id=item.getLong("Id");require(id>cursor);cursor=id
                result.add(PoolEntry(id,item.getString("Name"),item.getBoolean("Directory"),item.getLong("Size"),item.getString("Hash")))
            }
        }
        return result
    }
    fun upload(parent:Long,name:String,size:Long,source:InputStream,progress:(Long,Long)->Unit){
        require(size>=0)
        val id=call("begin",JSONObject().put("Parent",parent).put("Name",name).put("Size",size)).first.getLong("Id")
        val digest=java.security.MessageDigest.getInstance("SHA-256")
        val buffer=ByteArray(48*1024);var offset=0L
        while(offset<size){
            val count=source.read(buffer,0,minOf(size-offset,buffer.size.toLong()).toInt());require(count>0){"Source changed"}
            val data=buffer.copyOf(count)
            val ack=call("write",JSONObject().put("Id",id).put("Offset",offset),data).first
            offset+=count;require(ack.getLong("Id")==offset);digest.update(data);progress(offset,size)
        }
        require(source.read()==-1){"Source size changed"}
        val committed=call("commit",JSONObject().put("Id",id).put("Hash",Wire.hex(digest.digest()))).first
        require(committed.getLong("Id")==id)
    }
    fun download(item:PoolEntry,target:OutputStream,progress:(Long,Long)->Unit){
        require(!item.folder && item.size>=0 && item.hash.matches(Regex("[a-fA-F0-9]{64}")))
        val digest=java.security.MessageDigest.getInstance("SHA-256")
        var offset=0L
        while(offset<item.size){
            val data=call("read",JSONObject().put("Id",item.id).put("Offset",offset)).second?:error("Missing data")
            require(data.size.toLong()==minOf(item.size-offset,48*1024L))
            target.write(data);digest.update(data);offset+=data.size;progress(offset,item.size)
        }
        require(Wire.hex(digest.digest()).equals(item.hash,true)){"Download integrity check failed"}
    }
}
