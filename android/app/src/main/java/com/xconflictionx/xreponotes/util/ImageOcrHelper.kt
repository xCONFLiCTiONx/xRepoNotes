package com.xconflictionx.xreponotes.util

import android.graphics.Bitmap
import com.google.mlkit.vision.common.InputImage
import com.google.mlkit.vision.text.TextRecognition
import com.google.mlkit.vision.text.latin.TextRecognizerOptions
import kotlinx.coroutines.suspendCancellableCoroutine
import kotlin.coroutines.resume
import kotlin.coroutines.resumeWithException

object ImageOcrHelper {
    suspend fun extractText(bitmap: Bitmap): String = suspendCancellableCoroutine { cont ->
        val recognizer = TextRecognition.getClient(TextRecognizerOptions.DEFAULT_OPTIONS)
        val inputImage = InputImage.fromBitmap(bitmap, 0)
        recognizer.process(inputImage)
            .addOnSuccessListener { visionText ->
                recognizer.close()
                if (cont.isActive) {
                    cont.resume(visionText.text.trim())
                }
            }
            .addOnFailureListener { e ->
                recognizer.close()
                if (cont.isActive) {
                    cont.resumeWithException(e)
                }
            }
        cont.invokeOnCancellation {
            try {
                recognizer.close()
            } catch (_: Exception) {
            }
        }
    }
}
