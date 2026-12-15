package local.deskbridge.mobile

import android.content.Intent
import android.app.Activity
import android.app.KeyguardManager
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.platform.LocalContext
import kotlinx.coroutines.*
import java.net.Socket
import java.util.concurrent.atomic.AtomicReference
import java.util.concurrent.atomic.AtomicBoolean

@Composable internal fun EnrollmentControl(model:MobileModel,success:()->Unit){
    val context=LocalContext.current
    val scope=rememberCoroutineScope()
    var status by remember{mutableStateOf("")}
    var busy by remember{mutableStateOf(false)}
    val current=remember{AtomicReference<Socket?>()}
    val retired=remember{AtomicBoolean(false)}
    fun stop(){retired.set(true);current.getAndSet(null)?.let{s->Thread{runCatching{s.close()}}.start()}}
    val life=androidx.lifecycle.compose.LocalLifecycleOwner.current
    DisposableEffect(life){
        val listener=androidx.lifecycle.LifecycleEventObserver{_,e->if(e==androidx.lifecycle.Lifecycle.Event.ON_STOP)stop()}
        life.lifecycle.addObserver(listener)
        onDispose{life.lifecycle.removeObserver(listener);stop()}
    }
    val scanner=rememberLauncherForActivityResult(ActivityResultContracts.StartActivityForResult()){result->
        if(result.resultCode==Activity.RESULT_OK){
            val id=runCatching{model.enrollmentIdentity}.getOrElse{status="Unlock the phone and retry. Your saved pairing was preserved.";return@rememberLauncherForActivityResult}
            runCatching{Invitation.parse(result.data?.getStringExtra("invitation")?:"",id)}.onFailure{status="Invalid or expired DeskBridge invitation."}.onSuccess{invitation->
                retired.set(false);busy=true;status="Compare controller "+id.take(8)+" and approve it on the Host."
                scope.launch{
                    try{
                        val pair=withContext(Dispatchers.IO){invitation.enroll{s->current.set(s);if(retired.get())s.close()}}
                        check(!retired.get()&&!context.getSystemService(KeyguardManager::class.java).isKeyguardLocked)
                        model.rememberEnrollment(pair);success()
                    }catch(_:Exception){status="Enrollment ended. Check Host approval and request a fresh code."}
                    finally{busy=false;current.set(null)}
                }
            }
        }
    }
    OutlinedButton(enabled=!busy,onClick={scanner.launch(Intent(context,QrScanActivity::class.java))}){Text("Scan QR Code")}
    if(status.isNotEmpty())Text(status)
}
