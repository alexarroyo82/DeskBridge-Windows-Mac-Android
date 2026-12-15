package local.deskbridge.mobile

import org.junit.Test
import org.junit.Assert.*
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import org.robolectric.annotation.Config
import java.util.UUID

@RunWith(RobolectricTestRunner::class)
@Config(sdk=[35],manifest=Config.NONE)
class EnrollmentPersistenceTest{
    @Test fun enrollmentAndManualPairingUseOneDurableRecord(){
        var record:Pairing?=null
        val store=object:PairingPersistence{
            override fun load()=record
            override fun save(host:String,port:Int,code:String,identity:String)=Pairing(host,port,code,identity).also{it.validate();record=it}
        }
        val ctx=org.robolectric.RuntimeEnvironment.getApplication()
        val m=MobileModel(ctx,store)
        val pair=Pairing("192.168.1.5",24873,"DB1."+"0".repeat(64)+"."+"F".repeat(64),m.enrollmentIdentity)
        m.rememberEnrollment(pair)
        val resumed=MobileModel(ctx,store)
        assertTrue(resumed.paired);assertEquals(pair.identity,resumed.enrollmentIdentity);assertFalse(resumed.files.allowed)
        resumed.configure(pair.host,pair.port,pair.code);assertEquals(pair,record)
        val old=MobileModel(ctx,store);assertEquals(pair.identity,old.enrollmentIdentity)
    }
}
