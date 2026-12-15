package local.deskbridge.mobile

import android.Manifest
import android.app.Activity
import android.content.Intent
import android.content.pm.PackageManager
import android.graphics.ImageFormat
import android.hardware.camera2.*
import android.media.ImageReader
import android.os.*
import android.view.*
import android.widget.*
import com.google.zxing.*
import com.google.zxing.common.HybridBinarizer
import com.google.zxing.qrcode.QRCodeReader
import java.util.concurrent.atomic.AtomicBoolean

class QrScanActivity:Activity(), SurfaceHolder.Callback {
    private lateinit var preview:SurfaceView
    private lateinit var decoder:HandlerThread
    private val found=AtomicBoolean(false)
    private var camera:CameraDevice?=null
    private var images:ImageReader?=null
    private var generation=0
    private var opening=false
    private var resumed=false
    override fun onCreate(state:Bundle?){
        super.onCreate(state)
        decoder=HandlerThread("DeskBridgeQR").apply{start()}
        preview=SurfaceView(this)
        setContentView(LinearLayout(this).apply{
            orientation=LinearLayout.VERTICAL
            addView(TextView(context).apply{text="Point the camera at the DeskBridge pairing code."})
            addView(preview,LinearLayout.LayoutParams(-1,0,1f))
            addView(Button(context).apply{text="Cancel";setOnClickListener{finish()}})
        })
        preview.holder.addCallback(this)
        if(checkSelfPermission(Manifest.permission.CAMERA)!=PackageManager.PERMISSION_GRANTED)
            requestPermissions(arrayOf(Manifest.permission.CAMERA),1)
    }
    override fun onRequestPermissionsResult(code:Int,permissions:Array<out String>,results:IntArray){
        super.onRequestPermissionsResult(code,permissions,results)
        if(results.firstOrNull()==PackageManager.PERMISSION_GRANTED)open() else finish()
    }
    override fun onResume(){super.onResume();resumed=true;open()}
    override fun onPause(){resumed=false;closeCamera();super.onPause()}
    override fun onDestroy(){decoder.quitSafely();super.onDestroy()}
    override fun surfaceCreated(holder:SurfaceHolder){open()}
    override fun surfaceChanged(holder:SurfaceHolder,format:Int,width:Int,height:Int){}
    override fun surfaceDestroyed(holder:SurfaceHolder){closeCamera()}
    private fun closeCamera(){generation++;opening=false;camera?.close();camera=null;images?.close();images=null}
    private fun fail(){if(!isFinishing){Toast.makeText(this,"Camera unavailable. Manual pairing is available.",Toast.LENGTH_SHORT).show();finish()}}
    @android.annotation.SuppressLint("MissingPermission")
    private fun open(){
        if(!resumed||opening||camera!=null||!preview.holder.surface.isValid||checkSelfPermission(Manifest.permission.CAMERA)!=PackageManager.PERMISSION_GRANTED)return
        val manager=getSystemService(CameraManager::class.java);val token=++generation;opening=true
        try{
            val id=manager.cameraIdList.firstOrNull{manager.getCameraCharacteristics(it).get(CameraCharacteristics.LENS_FACING)==CameraCharacteristics.LENS_FACING_BACK}?:manager.cameraIdList.first()
            val sizes=manager.getCameraCharacteristics(id).get(CameraCharacteristics.SCALER_STREAM_CONFIGURATION_MAP)!!
            val size=sizes.getOutputSizes(ImageFormat.YUV_420_888).filter{it.width<=1280&&it.height<=1280}.maxByOrNull{it.width*it.height}?:error("Camera resolution")
            val previewSize=sizes.getOutputSizes(SurfaceHolder::class.java).filter{it.width<=1280&&it.height<=1280}.minByOrNull{kotlin.math.abs(it.width-size.width)+kotlin.math.abs(it.height-size.height)}?:error("Preview")
            preview.holder.setFixedSize(previewSize.width,previewSize.height)
            val reader=ImageReader.newInstance(size.width,size.height,ImageFormat.YUV_420_888,2)
            images=reader
            var last=0L
            reader.setOnImageAvailableListener({source->
                try{source.acquireLatestImage()?.use{image->
                    val now=SystemClock.elapsedRealtime();if(found.get()||now-last<150)return@use
                    last=now
                    val plane=image.planes[0];val buffer=plane.buffer;val start=buffer.position()
                    val w=image.width;val h=image.height;val pixels=ByteArray(w*h)
                    for(y in 0 until h){
                        val row=start+y*plane.rowStride
                        if(plane.pixelStride==1){buffer.position(row);buffer.get(pixels,y*w,w)}
                        else for(x in 0 until w)pixels[y*w+x]=buffer.get(row+x*plane.pixelStride)
                    }
                    val qr=QRCodeReader().decode(BinaryBitmap(HybridBinarizer(PlanarYUVLuminanceSource(pixels,w,h,0,0,w,h,false)))).text
                    if(qr.length<=384&&found.compareAndSet(false,true))runOnUiThread{if(resumed && generation==token){setResult(RESULT_OK,Intent().putExtra("invitation",qr));finish()}else found.set(false)}
                }}catch(_:ReaderException){}catch(_:IllegalStateException){}
            },Handler(decoder.looper))
            manager.openCamera(id,object:CameraDevice.StateCallback(){
                override fun onOpened(device:CameraDevice){
                    if(!resumed||generation!=token){device.close();return}
                    camera=device;opening=false
                    try{
                        val surfaces=listOf(preview.holder.surface,reader.surface)
                        val callback=object:CameraCaptureSession.StateCallback(){
                            override fun onConfigured(session:CameraCaptureSession){
                                if(camera!==device){session.close();return}
                                try{
                                    val request=device.createCaptureRequest(CameraDevice.TEMPLATE_PREVIEW)
                                    surfaces.forEach{request.addTarget(it)}
                                    session.setRepeatingRequest(request.build(),null,null)
                                }catch(_:Exception){fail()}
                            }
                            override fun onConfigureFailed(session:CameraCaptureSession){if(generation==token)fail()}
                        }
                        device.createCaptureSession(android.hardware.camera2.params.SessionConfiguration(android.hardware.camera2.params.SessionConfiguration.SESSION_REGULAR,surfaces.map{android.hardware.camera2.params.OutputConfiguration(it)},mainExecutor,callback))
                    }catch(_:Exception){fail()}
                }
                override fun onDisconnected(device:CameraDevice){device.close();if(generation==token)fail()}
                override fun onError(device:CameraDevice,error:Int){onDisconnected(device)}
            },Handler(Looper.getMainLooper()))
        }catch(_:Exception){fail()}
    }
}
