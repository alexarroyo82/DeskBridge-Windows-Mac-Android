package local.deskbridge.mobile

import android.app.KeyguardManager
import android.content.Context
import android.content.pm.PackageManager
import android.os.Build
import android.os.Bundle
import android.os.SystemClock
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.SystemBarStyle
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.lifecycle.ViewModelProvider

class MainActivity: ComponentActivity() {
    private lateinit var model: MobileModel
    private var keyboardEditor: RemoteEditor?=null
    private var incoming by mutableStateOf(emptyList<android.net.Uri>())
    private var shareGeneration by mutableLongStateOf(0L)
    private var showFiles by mutableStateOf(false)
    override fun onNewIntent(intent:android.content.Intent){super.onNewIntent(intent);receiveShare(intent)}
    private fun receiveShare(intent:android.content.Intent){val items=runCatching{sharedDocuments(intent)}.getOrDefault(emptyList());if(items.isNotEmpty()){incoming=items;shareGeneration++;showFiles=true}}
    private var pickerReturned=false
    private var started=false
    private var resumed=false
    private fun unlocked()=getSystemService(android.os.PowerManager::class.java).isInteractive&&
        !getSystemService(KeyguardManager::class.java).isKeyguardLocked
    private val screenOff=object:android.content.BroadcastReceiver(){
        override fun onReceive(context:Context,intent:android.content.Intent){model.setEligible(false)}
    }
    internal fun pickerFinished(){pickerReturned=true;finishVisiblePicker()}
    private fun finishVisiblePicker(){
        if(pickerReturned&&started&&resumed&&hasWindowFocus()&&unlocked()&&allowed()){
            pickerReturned=false;model.finishPicker();updateEligibility()
        }
    }
    override fun onWindowFocusChanged(focus:Boolean){super.onWindowFocusChanged(focus);if(focus&&::model.isInitialized)finishVisiblePicker()}
    override fun onDestroy(){unregisterReceiver(screenOff);if(model.waitingForPicker)model.setEligible(false);super.onDestroy()}
    private var lanGranted by mutableStateOf(false)
    private val lanPermission=registerForActivityResult(ActivityResultContracts.RequestPermission()){lanGranted=allowed();updateEligibility()}
    private fun allowed()=Build.VERSION.SDK_INT<37||checkSelfPermission("android.permission.ACCESS_LOCAL_NETWORK")==PackageManager.PERMISSION_GRANTED
    private fun updateEligibility(){if(::model.isInitialized)model.setEligible(started&&allowed()&&unlocked())}
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState);enableEdgeToEdge();model=ViewModelProvider(this)[MobileModel::class.java];lanGranted=allowed()
        registerReceiver(screenOff,android.content.IntentFilter(android.content.Intent.ACTION_SCREEN_OFF))
        if(savedInstanceState==null)receiveShare(intent) else showFiles=savedInstanceState.getBoolean("filesVisible")
        setContent {
            val store=remember{UiPreferencesStore(applicationContext)}
            var preferences by remember{mutableStateOf(store.load())}
            val dark=MobileAppearance.dark(preferences.theme,isSystemInDarkTheme())
            SideEffect {
                val bars=if(dark)SystemBarStyle.dark(0)else SystemBarStyle.light(0,0)
                enableEdgeToEdge(statusBarStyle=bars,navigationBarStyle=bars)
            }
            MaterialTheme(colorScheme=MobileAppearance.colors(dark)) {
                PoolScreen(model,incoming,shareGeneration,showFiles){showFiles=false}
                if(!showFiles)MobileScreen(model,lanGranted,{lanPermission.launch("android.permission.ACCESS_LOCAL_NETWORK")},{updateEligibility()},{keyboardEditor=it},
                    preferences,dark,{preferences=it.normalized()},{store.save(preferences)},{model.resetInput();showFiles=true})
            }
        }
        if(!allowed())lanPermission.launch("android.permission.ACCESS_LOCAL_NETWORK")
    }
    override fun onSaveInstanceState(out:Bundle){out.putBoolean("filesVisible",showFiles);super.onSaveInstanceState(out)}
    override fun onStart(){super.onStart();started=true;updateEligibility()}
    override fun onResume(){super.onResume();resumed=true;lanGranted=allowed();updateEligibility();finishVisiblePicker()}
    override fun onPause(){resumed=false;keyboardEditor?.cancelPending();if(::model.isInitialized)model.resetInput();super.onPause()}
    override fun onTopResumedActivityChanged(isTopResumedActivity: Boolean){super.onTopResumedActivityChanged(isTopResumedActivity);if(!isTopResumedActivity&&::model.isInitialized){keyboardEditor?.cancelPending();model.resetInput()}}
    override fun onStop(){started=false;model.resetInput();if(!model.waitingForPicker||!unlocked()||!allowed())model.setEligible(false);super.onStop()}
}

@OptIn(ExperimentalLayoutApi::class)
@Composable internal fun MobileScreen(model: MobileModel,lanAllowed: Boolean,requestLan: ()->Unit,reconnect: ()->Unit,onEditor: (RemoteEditor)->Unit,
    preferences: UiPreferences,dark: Boolean,onPreferences: (UiPreferences)->Unit,savePreferences: ()->Unit,openFiles: ()->Unit={}) {
    val status by model.state.collectAsState()
    val reset by model.inputResets.collectAsState()
    val needsPairing by model.pairingRequired.collectAsState()
    var pairing by remember { mutableStateOf(needsPairing) }
    LaunchedEffect(needsPairing){pairing=needsPairing}
    var keyboard by remember { mutableStateOf(false) }
    var options by remember { mutableStateOf(false) }
    var held by remember { mutableStateOf(setOf<Int>()) }
    var editor by remember { mutableStateOf<RemoteEditor?>(null) }
    val density=LocalDensity.current.density.toDouble()
    val pad=remember(model){Trackpad(object:PadOutput {
        override fun move(x: Double,y: Double)=model.move(x,y)
        override fun button(down: Boolean)=model.button(1,down)
        override fun click()=model.click(1)
        override fun scroll(horizontal: Boolean,delta: Int)=model.wheel(horizontal,delta)
    })}
    SideEffect {pad.sensitivity=preferences.pointer.toDouble();pad.scrollSensitivity=preferences.scroll.toDouble();pad.stripSensitivity=preferences.strip.toDouble()}
    LaunchedEffect(status.connected,status.enabled,status.route,reset) {pad.cancel();held=emptySet();editor?.route(status.route);if(!status.connected)editor?.cancelPending()}
    DisposableEffect(pad){onDispose{pad.cancel();model.resetInput()}}
    Scaffold { insets ->
        BoxWithConstraints(Modifier.fillMaxSize().padding(insets).imePadding()) {
        val controlsMax=(maxHeight*0.55f).coerceAtMost(280.dp)
        Column(Modifier.fillMaxSize().padding(horizontal=16.dp,vertical=8.dp),verticalArrangement=Arrangement.spacedBy(8.dp)) {
            Row(Modifier.fillMaxWidth(),horizontalArrangement=Arrangement.SpaceBetween,verticalAlignment=Alignment.CenterVertically) {
                Text("DeskBridge",style=MaterialTheme.typography.titleLarge)
                Text("${status.count}/15",style=MaterialTheme.typography.titleMedium)
                TextButton(onClick=openFiles){Text("Files")}
                TextButton(onClick={pairing=true}){Text("Pairing")}
            }
            Text(if(status.connected)"${if(status.enabled)"Connected" else "Paused"} · ${status.target}" else status.detail,style=MaterialTheme.typography.labelLarge)
            if(status.connected&&status.detail!="Connected")Text(status.detail,style=MaterialTheme.typography.bodySmall)
            if(!lanAllowed)TextButton(onClick=requestLan){Text("Allow local-network access")}
            if(!status.connected)TextButton(onClick={model.retry();reconnect()}){Text("Retry")}
            Box(Modifier.weight(1f).fillMaxWidth().background(MobileAppearance.trackpad(dark),RoundedCornerShape(20.dp)).border(1.dp,MobileAppearance.border(dark),RoundedCornerShape(20.dp))
                .pointerInput(status.connected,status.enabled,density,preferences.stripEnabled) {
                    if(!status.connected||!status.enabled)return@pointerInput
                    awaitEachGesture {
                        val down=awaitFirstDown(requireUnconsumed=false)
                        val finger=Finger(down.id.value,down.position.x/density,down.position.y/density)
                        pad.start(finger,SystemClock.uptimeMillis(),ScrollStrip.hit(finger.x,size.width/density,preferences.stripEnabled));down.consume()
                        try {
                            while(true) {
                                val event=if(pad.pending)withTimeoutOrNull((pad.deadline-SystemClock.uptimeMillis()).coerceAtLeast(1)){awaitPointerEvent()} else awaitPointerEvent()
                                if(event==null){pad.tick(SystemClock.uptimeMillis());continue}
                                val fingers=event.changes.filter {it.pressed}.map {Finger(it.id.value,it.position.x/density,it.position.y/density)}
                                pad.sample(fingers,SystemClock.uptimeMillis());event.changes.forEach {it.consume()}
                                if(fingers.isEmpty())break
                            }
                        }finally{pad.cancel()}
                    }
                },contentAlignment=Alignment.Center) {
                Text(if(status.connected)"Move · Tap · Two-finger scroll\nHold to drag" else "Your wireless trackpad",color=MobileAppearance.text(dark),style=MaterialTheme.typography.bodyLarge,
                    modifier=Modifier.padding(end=if(preferences.stripEnabled)48.dp else 0.dp))
                if(preferences.stripEnabled)Box(Modifier.align(Alignment.CenterEnd).width(48.dp).fillMaxHeight().padding(4.dp)
                    .background(MobileAppearance.strip(dark),RoundedCornerShape(16.dp)),contentAlignment=Alignment.Center) {
                    Text("↕\nScroll",color=MobileAppearance.stripText(dark),style=MaterialTheme.typography.labelSmall)
                }
            }
            PageButtons(status.connected&&status.enabled,preferences.pages,model::page)
            Column(Modifier.heightIn(max=controlsMax).verticalScroll(rememberScrollState())) {
            FlowRow(horizontalArrangement=Arrangement.spacedBy(8.dp),verticalArrangement=Arrangement.spacedBy(4.dp)) {
                Button(onClick={model.click(1)},enabled=status.connected&&status.enabled){Text("Left Click")}
                Button(onClick={model.click(2)},enabled=status.connected&&status.enabled){Text("Right Click")}
                Button(onClick={model.action(1)},enabled=status.connected&&status.enabled&&!status.busy){Text("Capture")}
                Button(onClick={model.action(2)},enabled=status.connected&&status.enabled&&!status.busy){Text("Paste")}
                OutlinedButton(onClick={keyboard=!keyboard;if(keyboard)editor?.show()else{editor?.hide();model.resetInput();held=emptySet()}}){Text(if(keyboard)"Hide Keyboard" else "Show Keyboard")}
            }
            if(keyboard) {
                FlowRow(horizontalArrangement=Arrangement.spacedBy(4.dp)) {
                    for((label,code) in listOf("Ctrl" to 162,"Alt/Option" to 164,"Shift" to 160,(if(status.target=="Mac")"Command" else "Windows") to 91)) {
                        FilterChip(selected=code in held,onClick={val down=code !in held;held=if(down)held+code else held-code;model.key(code,down)},label={Text(label)},enabled=status.connected&&status.enabled)
                    }
                }
                FlowRow(horizontalArrangement=Arrangement.spacedBy(4.dp)) {
                    for((label,code) in listOf("←" to 37,"↑" to 38,"↓" to 40,"→" to 39,"Tab" to 9,"Esc" to 27,"Del" to 46,"⌫" to 8,"Enter" to 13))TextButton(onClick={model.tapKey(code)},enabled=status.connected&&status.enabled){Text(label)}
                }
                FlowRow(horizontalArrangement=Arrangement.spacedBy(4.dp)) {
                    for((label,key) in listOf("Copy" to 67,"Cut" to 88,"Select all" to 65,"Undo" to 90))TextButton(onClick={held=emptySet();model.resetInput();val modifier=if(status.target=="Mac")91 else 162;model.key(modifier,true);model.tapKey(key);model.key(modifier,false)},enabled=status.connected&&status.enabled){Text(label)}
                }
                Text(if(status.unicode)"Unicode text · no clipboard substitution" else "US keyboard text · Unicode/emoji need an optional receiver update",style=MaterialTheme.typography.labelSmall)
            }
            Row(verticalAlignment=Alignment.CenterVertically) {
                Text("Pointer",style=MaterialTheme.typography.labelSmall)
                Slider(value=preferences.pointer,onValueChange={onPreferences(preferences.copy(pointer=it))},onValueChangeFinished=savePreferences,valueRange=0.5f..3.0f,modifier=Modifier.weight(1f))
                TextButton(onClick={pad.cancel();held=emptySet();model.resetInput();editor?.cancelPending()}){Text("Cancel drag")}
            }
            TextButton(onClick={pad.cancel();options=true}){Text("Scroll & appearance")}
            }
            AndroidView(factory={context->RemoteEditor(context,model).also{editor=it;onEditor(it);it.route(status.route)}},modifier=Modifier.height(1.dp).fillMaxWidth(),update={it.route(status.route)})
        }
        }
    }
    if(pairing)PairingDialog(model,onDismiss={pairing=false},onSaved={pairing=false;reconnect()})
    if(options)ScrollAppearanceDialog(preferences,onPreferences,{savePreferences();options=false})
}

@Composable internal fun PageButtons(enabled: Boolean,pages: Float,onPage: (Boolean,Float)->Unit) {
    Row(Modifier.fillMaxWidth(),horizontalArrangement=Arrangement.spacedBy(8.dp)) {
        OutlinedButton(onClick={onPage(true,pages)},enabled=enabled,modifier=Modifier.weight(1f).heightIn(min=48.dp)){Text("Page Up")}
        OutlinedButton(onClick={onPage(false,pages)},enabled=enabled,modifier=Modifier.weight(1f).heightIn(min=48.dp)){Text("Page Down")}
    }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable internal fun ScrollAppearanceDialog(value: UiPreferences,onChange: (UiPreferences)->Unit,onDone: ()->Unit) {
    AlertDialog(onDismissRequest=onDone,title={Text("Scroll & appearance")},text={Column(Modifier.verticalScroll(rememberScrollState()),verticalArrangement=Arrangement.spacedBy(8.dp)) {
        Text("Two-finger scroll · %.1f×".format(value.scroll))
        Slider(value=value.scroll,onValueChange={onChange(value.copy(scroll=it))},valueRange=.25f..12f)
        Row(Modifier.fillMaxWidth(),verticalAlignment=Alignment.CenterVertically,horizontalArrangement=Arrangement.SpaceBetween) {
            Text("Right-edge scroll strip",modifier=Modifier.weight(1f))
            Switch(checked=value.stripEnabled,onCheckedChange={onChange(value.copy(stripEnabled=it))})
        }
        Text("Strip speed · %.1f×".format(value.strip))
        Slider(value=value.strip,onValueChange={onChange(value.copy(strip=it))},valueRange=.25f..12f,enabled=value.stripEnabled)
        Text("Speed is relative to 2.1 scrolling. New default: 4×. Start inside the strip for vertical scrolling; start outside for normal pointer gestures.",style=MaterialTheme.typography.bodySmall)
        Text("Navigation distance")
        FlowRow(horizontalArrangement=Arrangement.spacedBy(8.dp)) {
            for(pages in PageNavigation.DISTANCES)FilterChip(selected=value.pages==pages,onClick={onChange(value.copy(pages=pages))},label={Text(PageNavigation.label(pages))})
        }
        Text("Below 1×: approximate wheel distance, not an exact page. 1× and above: native Page Up / Page Down. Independent of scroll sensitivity; application focus determines what moves.",style=MaterialTheme.typography.bodySmall)
        Text("Theme")
        FlowRow(horizontalArrangement=Arrangement.spacedBy(8.dp)) {
            for(choice in listOf(ThemeChoice.SYSTEM,ThemeChoice.DARK,ThemeChoice.LIGHT))FilterChip(selected=value.theme==choice,onClick={onChange(value.copy(theme=choice))},label={Text(choice.name.lowercase().replaceFirstChar{it.uppercase()})})
        }
    }},confirmButton={TextButton(onClick=onDone){Text("Done")}})
}

@Composable internal fun PairingDialog(model: MobileModel,onDismiss: ()->Unit,onSaved: ()->Unit) {
    var host by remember {mutableStateOf(model.host)};var port by remember {mutableStateOf(model.port.toString())};var code by remember {mutableStateOf("")};var error by remember {mutableStateOf("")}
    AlertDialog(onDismissRequest=onDismiss,title={Text("Pair with Windows Host")},text={Column(verticalArrangement=Arrangement.spacedBy(10.dp)) {
        EnrollmentControl(model,onSaved)
        Text("Or enter the Host address and Mobile pairing code manually.")
        OutlinedTextField(host,{host=it},label={Text("Host hostname / private IPv4")},singleLine=true)
        OutlinedTextField(port,{port=it},label={Text("Mobile TCP port")},singleLine=true,keyboardOptions=KeyboardOptions(keyboardType=KeyboardType.Number))
        OutlinedTextField(code,{code=it},label={Text("Mobile pairing code")},visualTransformation=PasswordVisualTransformation(),singleLine=true)
        if(error.isNotEmpty())Text(error,color=MaterialTheme.colorScheme.error)
    }},confirmButton={TextButton(onClick={try{model.configure(host,port.toIntOrNull()?:0,code);onSaved()}catch(_: Exception){error="Check Host, port and the complete DB1 Mobile code"}}){Text("Save and Connect")}},dismissButton={TextButton(onClick=onDismiss){Text("Cancel")}})
}
