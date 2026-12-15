package local.deskbridge.mobile
import org.junit.Assert.*
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import org.robolectric.annotation.Config

@RunWith(RobolectricTestRunner::class)
@Config(sdk=[35],manifest=Config.NONE)
class PairingRecoveryTest {
    private class Store:PairingPersistence {
        var locked=true;var saves=0
        val pair=Pairing("desktop",24873,"DB1."+"A".repeat(64)+"."+"B".repeat(64),"01234567-89ab-cdef-0123-456789abcdef")
        override fun load():Pairing? {check(!locked);return pair}
        override fun save(host:String,port:Int,code:String,identity:String):Pairing{saves++;return pair}
    }
    @Test fun temporaryKeystoreLockDoesNotDestroyPairing(){val s=Store();val m=MobileModel(RuntimeEnvironment.getApplication(),s);assertFalse(m.paired);s.locked=false;m.restorePairing();assertTrue(m.paired);assertFalse(m.pairingRequired.value);assertEquals(0,s.saves);assertEquals("desktop",m.host)}
    @Test fun repeatedUnlockRestoreDoesNotCreateNewIdentity(){val s=Store();val m=MobileModel(RuntimeEnvironment.getApplication(),s);s.locked=false;repeat(5){m.restorePairing()};assertTrue(m.paired);assertEquals(0,s.saves)}
}
