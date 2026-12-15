package local.deskbridge.mobile

import android.app.KeyguardManager
import android.content.Intent
import android.os.Looper
import androidx.lifecycle.ViewModelProvider
import org.junit.Assert.*
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.Robolectric
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows.shadowOf
import org.robolectric.annotation.Config

@RunWith(RobolectricTestRunner::class)
@Config(sdk=[35])
class ForegroundFileAccessTest {
    // Exercise the actual lifecycle observer with an in-memory file offer. No socket is opened.
    private fun offer(model:MobileModel):FileOperation {
        model.setEligible(true)
        val pin="B".repeat(64)
        val pair=Pairing("fixture.invalid",24873,"DB1."+"A".repeat(64)+"."+pin,"fixture")
        model.files.replace(pair,pair.host,32000,"DB1."+"C".repeat(64)+"."+pin){true}
        return model.files.acquire()
    }
    @Test fun ordinaryBackgroundCancelsFileOperation(){
        val activity=Robolectric.buildActivity(MainActivity::class.java).create().start().resume()
        val model=ViewModelProvider(activity.get())[MobileModel::class.java]
        val op=offer(model)
        activity.pause().stop()
        assertFalse(model.files.allowed);assertTrue(runCatching{op.checkActive()}.isFailure)
        activity.restart().start().resume()
        assertFalse(model.files.allowed)
        activity.pause().stop().destroy()
    }
    @Test fun screenOffAndPickerReturnBehindLockDoNotRestoreAuthority(){
        val activity=Robolectric.buildActivity(MainActivity::class.java).create().start().resume()
        val instance=activity.get()
        val model=ViewModelProvider(instance)[MobileModel::class.java]
        offer(model)
        val guard=shadowOf(instance.getSystemService(KeyguardManager::class.java))
        guard.setKeyguardLocked(true)
        instance.sendBroadcast(Intent(Intent.ACTION_SCREEN_OFF))
        shadowOf(Looper.getMainLooper()).idle()
        assertFalse(model.files.allowed)
        instance.pickerFinished()
        assertFalse(model.state.value.enabled)
        assertFalse(model.files.allowed)
        guard.setKeyguardLocked(false)
        activity.pause().stop().destroy()
    }
}
