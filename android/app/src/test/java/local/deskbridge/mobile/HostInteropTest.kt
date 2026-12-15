package local.deskbridge.mobile

import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Assume.assumeTrue
import org.junit.Test
import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.File
import java.util.UUID

class HostInteropTest {
    @Test fun actualKotlinTransportToProductionHost() {
        val endpoint=System.getProperty("deskbridge.interop")
        assumeTrue("Optional isolated Host fixture was not started",endpoint!=null)
        val j=JSONObject(File(endpoint!!).readText());val identity=UUID.randomUUID().toString()
        val code=j.getString("Code");val pieces=code.split('.')
        for(bad in listOf("DB1.${pieces[1]}."+"0".repeat(64),"DB1."+"0".repeat(64)+".${pieces[2]}")) {
            var rejected=false
            try{Wire.connect(Pairing(j.getString("Host"),j.getInt("Port"),bad,identity)){}.close()}catch(_: Exception){rejected=true}
            assertTrue("Wrong pin/secret must fail before controller authorization",rejected)
        }
        Wire.connect(Pairing(j.getString("Host"),j.getInt("Port"),j.getString("Code"),identity)){}.use { socket ->
            val input=DataInputStream(socket.inputStream);val output=DataOutputStream(socket.outputStream)
            var seq=0L;var ticket=0L;var route=0L;var lease=""
            fun send(p: JSONObject){Wire.write(output,p.put("Session",lease).put("Revision",ticket).put("Sequence",++seq).put("Route",route))}
            fun status(predicate: (JSONObject)->Boolean): JSONObject {
                val until=System.currentTimeMillis()+15000
                while(System.currentTimeMillis()<until) {
                    val p=Wire.read(input)
                    if(p.getString("Kind") in listOf("mobile-welcome","mobile-status")) {lease=p.getString("Session");ticket=p.getLong("Revision");route=p.getString("Id").toLong();if(predicate(p))return p}
                    if(lease.isNotEmpty())send(JSONObject().put("Kind","ping"))
                };error("Host status timed out")
            }
            status {it.getString("Kind")=="mobile-welcome"}
            send(JSONObject().put("Kind","mobile-hello").put("Code",1).put("Id",identity));status {it.getString("Kind")=="mobile-status"}
            send(JSONObject().put("Kind","mobile-move").put("X",10).put("Y",5))
            send(JSONObject().put("Kind","mobile-text").put("Text","interop"))
            val capture=UUID.randomUUID().toString()
            repeat(2){send(JSONObject().put("Kind","mobile-action").put("Code",1).put("Id",capture))}
            assertEquals(1,status {it.optInt("Code")==1}.getInt("Code"))
            send(JSONObject().put("Kind","mobile-action").put("Code",2).put("Id",UUID.randomUUID().toString()))
            assertEquals(0,status {it.optInt("Code")==0}.getInt("Code"))
            send(JSONObject().put("Kind","mobile-key").put("Code",160).put("Down",true))
            status {true} // FIFO reader has processed the key before closing.
        }
    }
}
