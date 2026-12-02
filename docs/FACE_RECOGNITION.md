# FACE_RECOGNITION.md — People & Faces Specification

## Purpose

People & Faces is a post-MVP feature for helping users find photos by people while keeping Pearl Photos private, local, and user-controlled.

Pearl Photos should eventually support:

- Detecting faces in photos.
- Grouping visually similar faces.
- Showing Unknown person groups.
- Allowing the user to name a person.
- Showing all photos with a person.
- Searching by one or more people.
- Merging incorrectly split people.
- Splitting incorrectly merged people.
- Hiding a person.
- Deleting all face data without deleting original photos.

This document is a specification and safety boundary. It does not authorize implementation during MVP.

## Roadmap Status

Face recognition is NOT in MVP.

MVP must focus on:

- Local library setup.
- Folder import.
- iPhone import.
- Staging pipeline.
- Exact duplicate detection.
- Originals preservation.
- Thumbnails.
- Basic metadata.
- Photo and video viewer.
- Recent Imports.
- Trash.
- Diagnostics.
- Onboarding.
- Backup basics.

In MVP, only documentation or inert placeholders are allowed, and only when they do not affect core work. Real face detection, face recognition, face clustering, People UI, face jobs, and face database migrations belong to a later roadmap phase after import, storage, and viewer workflows are stable.

## Non-Goals

Pearl Photos must not implement:

- Cloud face recognition.
- Online AI face recognition.
- Uploading photos for face processing.
- Uploading face embeddings.
- Automatic naming without user confirmation.
- Hidden face indexing without explicit opt-in.
- Face recognition in MVP.
- Models without a clear license.
- AGPL models or AGPL face-recognition code in core without explicit approval.
- Logging face embeddings, face crops, names, or private face data.
- Detecting sensitive attributes such as age, gender, race, ethnicity, health, emotion, political attributes, religious attributes, or similar creepy biometric crap.

## Privacy By Design

Face recognition is OFF by default.

User control requirements:

- The user must explicitly enable face recognition before any face processing begins.
- Everything must run locally on the user's machine.
- Photos, face crops, embeddings, clusters, names, and face actions must not be uploaded.
- The user can delete all face data at any time.
- Deleting face data must not delete original photos.
- Face data must not be written into normal logs.
- Diagnostics must avoid private face data and should use only technical error codes and ids.

## Future Architecture

The future People & Faces architecture is planned, not implemented.

Planned future project/module boundary:

- `PearlPhotos.ML`

Planned future components:

- `FaceDetection`
- `FaceAlignment`
- `FaceEmbedding`
- `FaceClustering`
- `ModelRegistry`
- `PeopleIndex`
- `FaceSearchIndex`

Planned future job types:

- `DetectFacesJob`
- `GenerateFaceEmbeddingJob`
- `ClusterFacesJob`
- `RebuildPeopleIndexJob`

Planned future repositories:

- `PeopleRepository`
- `FaceRepository`
- `FaceEmbeddingRepository`
- `MLModelRepository`

Architecture rules:

- `PearlPhotos.ML` must stay isolated from core import and storage correctness.
- Import must never require ML to succeed.
- Viewer and grid must never block on ML jobs.
- ML runtime dependencies must not be added until a task explicitly approves face implementation and model/license review.

## Future Data Model

Do not create migrations now. These entities describe the future schema direction only.

Planned future tables:

- `people`: user-named people, hidden state, cover face, creation and update timestamps.
- `faces`: one detected face linked to an asset, bounding box, detection confidence, optional person assignment, rejected state.
- `face_embeddings`: local embedding vectors or vector references, model id, dimensions, hash, created timestamp.
- `face_clusters`: generated groups of similar unknown or known faces.
- `face_cluster_members`: face-to-cluster membership with score and clustering run id.
- `ml_models`: installed model registry with name, version, source, license, file hash, runtime, and status.
- `face_actions`: user corrections such as assign, rename, merge, split, hide, reject, and delete face data.

User-authored people names, merges, splits, hides, and rejects are important user data. Derived detections, embeddings, and clusters are rebuildable only if the model and settings are still compatible.

## Model Policy

No model may be used without license metadata.

Forbidden model intake:

- Mystery weights.
- Random ONNX files from GitHub issues.
- Model files from forum comments or unverified mirrors.
- Non-commercial pretrained models in a commercial or public build without explicit approval.
- AGPL models in core without explicit approval.

Every model must have:

- Name.
- Version.
- Source.
- License.
- Redistribution rights.
- Commercial-use status.
- File hash.
- Input description.
- Output description.

Preferred future runtime:

- ONNX Runtime, after dependency and license review.

Possible future detector candidates, only after license review:

- SCRFD ONNX.
- RetinaFace ONNX.
- OpenCV DNN variants.

InsightFace warning:

- InsightFace code may be MIT, but pretrained models can have non-commercial restrictions. Do not bundle InsightFace pretrained models without explicit license approval for the exact model files.

## Future UX

Planned People UI:

- People page.
- Unknown person groups.
- Person detail page.
- Rename person.
- Change cover.
- Merge people.
- Split person.
- Hide person.
- Reject face.
- Review suggestions.
- Delete face data.
- Search by people.

UX rules:

- The first face recognition screen must explain that processing is local and opt-in.
- Naming suggestions must require user confirmation.
- Unknown groups must remain unnamed until the user assigns a name.
- Delete all face data must be easy to find from privacy settings.

## Search Behavior

Future people search examples:

- `Рома`
- `Рома + Вова`
- `Рома 2024`
- `Рома Майнц`

Search rules:

- A single person query returns assets assigned to that person.
- Multi-person search returns assets containing all selected people unless the UI explicitly offers another mode.
- Date/place text may combine with people names only after basic search exists.

## Settings

Future settings location:

`Settings → Privacy → Face Recognition`

Required settings:

- Enable or disable face recognition.
- Pause indexing.
- Rebuild face index.
- Delete all face data.
- Worker intensity, later.
- Pause on battery.
- Pause while importing.

Disabling face recognition must prevent new face jobs. Existing face data remains local until the user chooses Delete all face data.

## Diagnostics

Future diagnostic error codes:

- `FaceModelNotInstalled`
- `FaceModelLicenseInvalid`
- `FaceModelLoadFailed`
- `FaceDetectionFailed`
- `FaceEmbeddingFailed`
- `FaceClusteringFailed`
- `FaceIndexCorrupted`
- `FaceDataDeleteFailed`
- `UnsupportedImageForFaceDetection`

Diagnostics can log:

- Technical failure status.
- `asset_id` when needed.
- Operation id.
- Error code.
- Non-private timing/count information.

Diagnostics must not log:

- Person names.
- Face embeddings.
- Face crops.
- Bounding box previews.
- Private face metadata.
- Sensitive-attribute guesses.

## Backup And Restore

User-named people and manual corrections are important user data.

Backup rules:

- User names, merges, splits, hides, rejects, and manual assignments should be backed up once People & Faces ships.
- Derived embeddings and face clusters are cache-like data that can be rebuildable.
- Advanced backup may optionally include face index cache later, but it must clearly label the privacy impact.
- Restore must validate model compatibility before trusting derived embeddings or clusters.
- Migrations must not lose user-named people or manual corrections.

Deleting all face data must remove people, faces, embeddings, clusters, and face actions according to the chosen product behavior, while preserving original photos and normal library records.

## Performance

Future performance requirements:

- Face processing runs in background workers.
- Processing is pausable and resumable.
- Recent imports are processed first when enabled.
- Face jobs must not block import.
- Face jobs must not block the viewer.
- Worker intensity controls are required before broad indexing.
- Low-power mode must reduce or pause processing.
- Pause on battery must be available for mobile Windows devices.
- Pause while importing must protect import throughput.

## Testing Plan

Future tests must cover:

- Bounding box normalization.
- Model registry validation.
- Opt-in and off-by-default behavior.
- Delete all face data.
- Merge person.
- Split person.
- Hide person.
- Assign face.
- Reject face.
- Search by person.
- Disable face recognition prevents new jobs.
- Diagnostics avoid names, embeddings, crops, and private face data.
- Migrations preserve user-named people and manual corrections.

## Rules That Must Never Be Violated

1. Do not implement faces in MVP.
2. Face recognition must be off by default.
3. Do not upload photos or face embeddings.
4. Do not use models without clear license.
5. Do not detect sensitive attributes.
6. Do not auto-name people without user confirmation.
7. Do not write face data to logs.
8. Do not block UI with ML jobs.
9. Do not lose user names during migration/rebuild.
10. Always provide Delete all face data.
