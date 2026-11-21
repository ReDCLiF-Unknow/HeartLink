package net.heartlink.watch

import android.content.Context
import android.hardware.Sensor
import android.hardware.SensorEvent
import android.hardware.SensorEventListener
import android.hardware.SensorManager
import android.util.Log
import androidx.health.services.client.HealthServices
import androidx.health.services.client.MeasureCallback
import androidx.health.services.client.data.Availability
import androidx.health.services.client.data.DataPointContainer
import androidx.health.services.client.data.DataType
import androidx.health.services.client.data.DataTypeAvailability
import androidx.health.services.client.data.DeltaDataType
import kotlin.math.roundToInt

/** Something that produces heart rate readings. */
interface HeartSource {
    /** [onBpm] gets each reading; [onStatus] gets short sensor status texts. */
    fun start(onBpm: (Int) -> Unit, onStatus: (String) -> Unit)
    fun stop()
}

/**
 * Wear OS Health Services (MeasureClient, HEART_RATE_BPM): the official way to read live heart rate,
 * about one reading per second. (Beat-to-beat timing would need the Samsung Health Sensor SDK; see README.)
 */
class HealthServicesSource(context: Context) : HeartSource {
    private val client = HealthServices.getClient(context).measureClient
    private var callback: MeasureCallback? = null

    override fun start(onBpm: (Int) -> Unit, onStatus: (String) -> Unit) {
        val cb = object : MeasureCallback {
            override fun onAvailabilityChanged(dataType: DeltaDataType<*, *>, availability: Availability) {
                if (availability is DataTypeAvailability) {
                    onStatus(
                        when (availability) {
                            DataTypeAvailability.AVAILABLE -> "Sensor OK"
                            DataTypeAvailability.ACQUIRING -> "Finding pulse…"
                            DataTypeAvailability.UNAVAILABLE_DEVICE_OFF_BODY -> "Watch not on wrist"
                            else -> "Sensor unavailable"
                        }
                    )
                }
            }

            override fun onDataReceived(data: DataPointContainer) {
                val last = data.getData(DataType.HEART_RATE_BPM).lastOrNull() ?: return
                val bpm = last.value.roundToInt()
                if (bpm > 0) onBpm(bpm)
            }
        }
        client.registerMeasureCallback(DataType.HEART_RATE_BPM, cb)
        callback = cb
        onStatus("Finding pulse…")
    }

    override fun stop() {
        callback?.let { runCatching { client.unregisterMeasureCallbackAsync(DataType.HEART_RATE_BPM, it) } }
        callback = null
    }
}

/** Fallback: Android's own heart rate sensor (Sensor.TYPE_HEART_RATE), in case Health Services pauses in the background. */
class RawSensorSource(context: Context) : HeartSource {
    private val sm = context.getSystemService(SensorManager::class.java)
    private var listener: SensorEventListener? = null

    override fun start(onBpm: (Int) -> Unit, onStatus: (String) -> Unit) {
        val sensor = sm.getDefaultSensor(Sensor.TYPE_HEART_RATE)
        if (sensor == null) {
            onStatus("No heart rate sensor")
            return
        }
        val l = object : SensorEventListener {
            override fun onSensorChanged(e: SensorEvent) {
                if (e.accuracy == SensorManager.SENSOR_STATUS_NO_CONTACT || e.accuracy == SensorManager.SENSOR_STATUS_UNRELIABLE) {
                    onStatus("Finding pulse…")
                    return
                }
                val bpm = e.values.firstOrNull()?.roundToInt() ?: return
                if (bpm > 0) { onBpm(bpm); onStatus("Sensor OK") }
            }

            override fun onAccuracyChanged(s: Sensor, accuracy: Int) {}
        }
        if (!sm.registerListener(l, sensor, SensorManager.SENSOR_DELAY_NORMAL)) {
            Log.w("HeartLink", "registerListener failed")
            onStatus("Sensor busy")
        }
        listener = l
        onStatus("Finding pulse…")
    }

    override fun stop() {
        listener?.let { sm.unregisterListener(it) }
        listener = null
    }
}
