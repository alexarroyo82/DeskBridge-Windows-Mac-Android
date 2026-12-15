package local.deskbridge.mobile

import android.app.Application
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asStateFlow
import org.json.JSONObject
import java.net.Socket
import java.util.UUID
import kotlin.random.Random

class MobileModel(app: Application,private val store: PairingPersistence): AndroidViewModel(app) {
    constructor(app: Application):this(app,PairingStore(app))
    private var pair: Pairing?=try{store.load()}catch(_: Exception){null}
    internal val filePairScope get()=pair
    val paired get()=pair!=null
    private val needsPairing=MutableStateFlow(pair==null)
    val pairingRequired=needsPairing.asStateFlow()
    val host get()=pair?.host ?: ""
    val port get()=pair?.port ?: 24873
    private val mutable=MutableStateFlow(HostStatus(detail=if(pair==null)"Pair with your Host" else "Disconnected"))
    val state=mutable.asStateFlow()
    private val resets=MutableStateFlow(0L)
    val inputResets=resets.asStateFlow()
    @Volatile private var eligible=false
    @Volatile private var socket: Socket?=null
    @Volatile private var link: MobileLink?=null
    val files=FileAccess()
    val enrollmentIdentity:String get(){
        restorePairing()
        pair?.let{return it.identity}
        check(store !is PairingStore||!store.hasStoredPairing()){"Unlock the saved Host pairing before enrollment."}
        // A lost approval reply must not strand the approved Host identity.
        val prefs=getApplication<Application>().getSharedPreferences("mobile-enrollment",0)
        prefs.getString("claimant",null)?.let{return it}
        val id=UUID.randomUUID().toString()
        check(prefs.edit().putString("claimant",id).commit()){"Cannot retain controller identity."}
        return id
    }
    fun rememberEnrollment(value: Pairing){
        require(value.identity==enrollmentIdentity)
        setEligible(false)
        pair=store.save(value.host,value.port,value.code,value.identity)
        needsPairing.value=false
    }
    private var job: Job?=null
    @Volatile private var epoch=0L
    fun configure(host: String,port: Int,code: String) {
        setEligible(false);pair=store.save(host,port,code,pair?.identity ?: UUID.randomUUID().toString());needsPairing.value=false;mutable.value=HostStatus(detail="Paired locally; connecting")
    }
    internal fun restorePairing() {
        if(pair==null){pair=try{store.load()}catch(_: Exception){null};needsPairing.value=pair==null}
    }
    @Volatile private var picking=false
    private var pickerDeadline:Job?=null
    val waitingForPicker get()=picking
    suspend fun preparePicker(){
        val session=link?:return
        if(!session.pickerSupported||!session.picker(true))return
        picking=true
        val ack=kotlinx.coroutines.withTimeoutOrNull(1200){
            while(link===session&&!session.pickerParked)delay(20)
            link===session&&session.pickerParked
        }==true
        if(!ack){setEligible(false);return}
        pickerDeadline=viewModelScope.launch{delay(90000);if(picking)setEligible(false)}
    }
    fun finishPicker(){
        if(!picking)return
        pickerDeadline?.cancel();pickerDeadline=null
        picking=false
        if(link?.picker(false)!=true)setEligible(false)
    }
    fun setEligible(value: Boolean) {
        if(value&&picking)return
        if(!value){picking=false;pickerDeadline?.cancel();pickerDeadline=null}
        // A process may be recreated behind the lock screen. A temporarily
        // unavailable unlocked-device Keystore key is retried after unlock,
        // never treated as authority to erase credentials or create an identity.
        if(value)restorePairing()
        if(value==eligible&&(!value||job?.isActive==true))return
        eligible=value;val generation=++epoch;files.clear();link?.close();link=null;try{socket?.close()}catch(_: Exception){};socket=null;job?.cancel();job=null
        if(!value){mutable.value=mutable.value.copy(connected=false,enabled=false,detail="Suspended");return}
        val config=pair ?: return
        job=viewModelScope.launch(Dispatchers.IO) {
            var wait=1000L
            while(isActive&&eligible&&epoch==generation&&!picking) {
                mutable.value=mutable.value.copy(connected=false,enabled=false,detail="Connecting…")
                try {
                    val secure=Wire.connect(config){s->if(!eligible||epoch!=generation)s.close()else socket=s}
                    if(!eligible||epoch!=generation){secure.close();break}
                    val session=MobileLink(secure,config.identity,{address,port,code->
                        if(eligible&&epoch==generation)files.replace(config,address,port,code){eligible&&epoch==generation}
                    }){s->if(eligible&&epoch==generation){mutable.value=s;if(s.connected)wait=1000}}
                    link=session;session.run()
                }catch(_: Exception){/* Never log pairing material or typed contents. */}
                finally{if(epoch==generation){files.clear();link?.close();link=null;try{socket?.close()}catch(_: Exception){};socket=null}}
                if(!isActive||!eligible||epoch!=generation||picking)break
                mutable.value=mutable.value.copy(connected=false,enabled=false,detail="Disconnected — retrying while visible")
                delay(wait+Random.nextLong(0,250));wait=(wait*2).coerceAtMost(30000)
            }
        }
    }
    fun retry(){val was=eligible;setEligible(false);if(was)setEligible(true)}
    fun resetInput(){resets.value++;link?.send(JSONObject().put("Kind","mobile-reset"))}
    fun move(x: Double,y: Double){if(x!=0.0||y!=0.0)link?.send(JSONObject().put("Kind","mobile-move").put("X",x.coerceIn(-4096.0,4096.0)).put("Y",y.coerceIn(-4096.0,4096.0)))}
    fun button(code: Int,down: Boolean){link?.send(JSONObject().put("Kind","mobile-button").put("Code",code).put("Down",down))}
    fun click(code: Int){button(code,true);button(code,false)}
    fun wheel(horizontal: Boolean,delta: Int){if(delta!=0)link?.send(JSONObject().put("Kind","mobile-wheel").put("Code",if(horizontal)1 else 0).put("Data",delta.coerceIn(-2400,2400)))}
    fun key(code: Int,down: Boolean){link?.send(JSONObject().put("Kind","mobile-key").put("Code",code).put("Down",down))}
    fun tapKey(code: Int){key(code,true);key(code,false)}
    fun page(up: Boolean,pages: Float) {
        val session=link ?: return
        val destination=session.status
        if(!destination.connected||!destination.enabled)return
        PageNavigation.send(up,pages,destination.route,session::send)
    }
    fun text(value: String,route: Long) {
        if(value.isEmpty())return
        if(value.length>256){mutable.value=mutable.value.copy(detail="Text commit is too large; nothing sent");return}
        link?.send(JSONObject().put("Kind","mobile-text").put("Text",value).put("Route",route))
    }
    fun action(code: Int){link?.send(JSONObject().put("Kind","mobile-action").put("Code",code).put("Id",UUID.randomUUID().toString()))}
    override fun onCleared(){setEligible(false);super.onCleared()}
}
