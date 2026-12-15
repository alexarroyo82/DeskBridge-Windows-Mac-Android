package local.deskbridge.mobile

import org.json.JSONObject

// Fractions use one bounded wheel command; whole distances retain native keys.
// All output is pinned to the connection/route at press, with no repeat worker.
object PageNavigation {
    val DISTANCES=listOf(.25f,.5f,.75f,1f,2f,3f,5f)
    // Approximate reference: eight Windows wheel notches (24 lines at the usual
    // three-line setting); the existing Mac receiver uses these as pixel units.
    // No viewport geometry is available. This is NOT an exact visible page.
    const val WHEEL_REFERENCE=960
    fun label(pages: Float)=pages.toString().removeSuffix(".0")+"×"
    fun send(up: Boolean,pages: Float,route: Long,emit: (JSONObject)->Boolean): Int {
        require(pages in DISTANCES)
        if(pages<1f) {
            val delta=(WHEEL_REFERENCE*pages).toInt()*(if(up)1 else -1)
            return if(emit(JSONObject().put("Kind","mobile-wheel").put("Code",0).put("Data",delta).put("Route",route)))1 else 0
        }
        val code=if(up)33 else 34
        var sent=0
        repeat(pages.toInt()) {
            fun key(down: Boolean)=JSONObject().put("Kind","mobile-key").put("Code",code).put("Down",down).put("Route",route)
            if(!emit(key(true)))return sent
            if(!emit(key(false)))return sent
            sent++
        }
        return sent
    }
}
