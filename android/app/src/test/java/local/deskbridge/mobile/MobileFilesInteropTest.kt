package local.deskbridge.mobile

import org.junit.Assert.*
import org.junit.Assume.assumeTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import org.json.JSONObject
import java.io.*
import java.net.Socket
import java.util.UUID
import javax.imageio.ImageIO
import com.google.zxing.*
import com.google.zxing.common.HybridBinarizer
import com.google.zxing.qrcode.QRCodeReader
import java.util.concurrent.atomic.AtomicReference

@RunWith(RobolectricTestRunner::class)
@Config(sdk=[35],manifest=Config.NONE)
class MobileFilesInteropTest{
    private val id=UUID.randomUUID().toString()
    private fun refused(f:()->Unit){try{f()}catch(_:Exception){return};fail("Expected refusal")}
    @Test fun malformedAndExpiredInvitations(){
        val code="DB1."+"E".repeat(64)+"."+"F".repeat(64)
        val text="DeskBridge-Join/1|192.168.1.5|45000|24873|1100|"+code
        assertEquals(24873,Invitation.parse(text,id,1000).mobilePort)
        for(bad in listOf(text+"|extra",text.replace("192.168.1.5","example.org"),text.replace("192.168.1.5","8.8.8.8"),
            text.replace("192.168.1.5","127.0.0.1"),text.replace("1100","1000"),text.replace("1100","5000"),text.replace("45000","0"),text.dropLast(1)))refused{Invitation.parse(bad,id,1000)}
    }
    @Test fun windowsInviteAndScopedPool(){
        val dir=System.getenv("DB_POOL_FIXTURE")
        assumeTrue("Requires isolated Windows fixture",dir!=null)
        fun file(name:String)=File(dir!!,name)
        fun invite(name:String):Invitation {
            val img=ImageIO.read(file(name));val w=img.width;val h=img.height
            val pixels=img.getRGB(0,0,w,h,null,0,w)
            val scanned=QRCodeReader().decode(BinaryBitmap(HybridBinarizer(RGBLuminanceSource(w,h,pixels)))).text
            val parsed=Invitation.parse(scanned,id)
            // Production parser excludes loopback. Rebind only the fixture endpoint.
            return Invitation(parsed.endpoint.copy(host="127.0.0.1"),parsed.mobilePort,parsed.expires)
        }
        fun waitFor(test:()->Boolean){val end=System.nanoTime()+10_000_000_000;while(!test()&&System.nanoTime()<end)Thread.sleep(15);assertTrue(test())}
        refused{invite("deny.png").enroll{}}
        val join=invite("invite.png")
        val pair=join.enroll{}
        refused{join.enroll{}}
        val access=FileAccess()
        val status=AtomicReference(HostStatus())
        val raw=Wire.connect(pair){}
        val last=AtomicReference<Pairing?>()
        val link=MobileLink(raw,id,{address,port,code->if(port!=0)last.set(Pairing(address,port,code,id));access.replace(pair,address,port,code){true}},{status.set(it)})
        val thread=Thread{try{link.run()}catch(_:Exception){}}.apply{start()}
        try{
            waitFor{status.get().connected}
            refused{access.acquire()}
            file("approve").writeText("approve")
            waitFor{access.allowed}
            val beforePicker=last.get()!!
            assertTrue(link.picker(true))
            waitFor{link.pickerParked&&!access.allowed}
            assertFalse(link.send(JSONObject().put("Kind","mobile-move").put("X",5).put("Y",0)))
            refused{Wire.connect(beforePicker){}.close()}
            assertTrue(link.picker(false))
            waitFor{!link.pickerParked&&access.allowed}
            assertNotEquals(beforePicker.code,last.get()!!.code)
            val op=access.acquire()
            var folder=0L
            val one=ByteArray(120000){(it%227).toByte()}
            try{op.connect().use{pool->
                val root=pool.call("status").first;assertTrue(root.getLong("Available")>one.size)
                folder=pool.call("mkdir",JSONObject().put("Name","Phone")).first.getLong("Id")
                val inner=pool.call("mkdir",JSONObject().put("Name","Nested").put("Parent",folder)).first.getLong("Id")
                assertTrue(pool.list(folder).single().folder)
                var updates=0
                listOf("screen.png" to one,"document.txt" to byteArrayOf(2,4,6)).forEach{(name,bytes)->
                    pool.upload(inner,name,bytes.size.toLong(),bytes.inputStream()){n,total->assertTrue(n in 1..total);updates++}
                }
                assertEquals(4,updates)
                val context=org.robolectric.RuntimeEnvironment.getApplication()
                val privateDir=kotlin.io.path.createTempDirectory().toFile()
                val docs=PoolSafFixture(privateDir)
                docs.attachInfo(context,android.content.pm.ProviderInfo().apply{authority=PoolSafFixture.AUTH;grantUriPermissions=true})
                org.robolectric.shadows.ShadowContentResolver.registerProviderInternal(PoolSafFixture.AUTH,docs)
                val uri=docs.input("unknown.png",one)
                PoolDocuments.upload(context,pool,op,inner,uri){_,_->}
                val download=pool.list(inner).first{it.name=="screen.png"}
                PoolDocuments.download(context,pool,op,docs.tree,download){_,_->}
                assertArrayEquals(one,docs.saved("screen.png"))
                refused{PoolDocuments.download(context,pool,op,docs.tree,download){_,_->}}
                refused{pool.upload(inner,"screen.png",0,byteArrayOf().inputStream()){_,_->}}
                refused{pool.call("begin",JSONObject().put("Name","oversized").put("Size",Long.MAX_VALUE))}
                val saved=mutableListOf<ByteArray>()
                val items=pool.list(inner)
                for(item in items){val out=ByteArrayOutputStream();pool.download(item,out){_,_->};saved.add(out.toByteArray())}
                assertArrayEquals(one,saved[0]);assertArrayEquals(byteArrayOf(2,4,6),saved[1])
                assertEquals(3,pool.list(inner).size)
                pool.call("remove",JSONObject().put("Id",items[0].id))
                assertArrayEquals(one,saved[0]);assertEquals(2,pool.list(inner).size)
                pool.call("clear");assertTrue(pool.list(0).isEmpty());assertArrayEquals(one,docs.saved("screen.png"));assertArrayEquals(one,docs.saved("unknown.png"))
                val stage=pool.call("begin",JSONObject().put("Name","cancel").put("Size",100)).first.getLong("Id")
                pool.call("write",JSONObject().put("Id",stage).put("Offset",0),ByteArray(10))
                file("transfer-open").writeText("pending")
                assertTrue(link.send(JSONObject().put("Kind","mobile-move").put("X",10).put("Y",5)))
                waitFor{file("input-seen").exists()}
                op.cancel()
                refused{pool.call("commit",JSONObject().put("Id",stage))}
            }}finally{access.release(op)}
            val next=access.acquire()
            try{next.connect().use{pool->
                assertEquals(0,pool.call("status").first.getLong("Reserved"))
                assertTrue(pool.list(0).isEmpty())
                pool.call("begin",JSONObject().put("Name","revoke").put("Size",100))
                file("revoke").writeText("revoke")
                waitFor{!access.allowed}
                refused{pool.call("status")}
                refused{access.acquire()}
                assertTrue(status.get().connected)
                refused{Wire.connect(last.get()!!){}.close()}
                file("done").writeText("done")
            }}finally{access.release(next)}
            waitFor{access.allowed}
            val second=access.acquire()
            try{second.connect().use{it.call("status")}}finally{access.release(second)}
            val old=last.get()!!
            link.close();thread.join(2000);access.clear()
            waitFor{file("retired").exists()}
            refused{Wire.connect(old){}.close()}
            val resumed=AtomicReference(HostStatus())
            val reopened=MobileLink(Wire.connect(pair){},id,{address,port,code->access.replace(pair,address,port,code){true}}){resumed.set(it)}
            val pump=Thread{try{reopened.run()}catch(_:Exception){}}.apply{start()}
            try{
                waitFor{resumed.get().connected&&access.allowed}
                val restored=access.acquire();try{restored.connect().use{it.call("status")}}finally{access.release(restored)}
                file("reconnected").writeText("yes");waitFor{file("verified-reconnect").exists()}
                assertTrue(reopened.picker(true));waitFor{reopened.pickerParked&&!access.allowed}
                file("parked-revoke").writeText("yes");waitFor{file("forgotten").exists()}
                assertTrue(reopened.picker(false));waitFor{!reopened.pickerParked}
                refused{access.acquire()};file("resume-denied").writeText("yes")
                waitFor{file("passed").exists()}
            }finally{reopened.close();pump.join(2000)}
        }finally{link.close();thread.join(2000)}
    }
}
