//
//  WhatsNewSheetView+allFeatures.swift
//  ExcalidrawZ
//
//  Created by Dove Zachary on 3/20/25.
//
//  When preparing a new release:
//  1. Keep the newest release content in featuresContent().
//  2. Move the previous featuresContent() rows into allFeaturesList() as a
//     dedicated WhatsNewVersionSection.
//  3. Keep version sections flat; do not extract per-version helper views.
//  4. Archive a current-release recap under its original version.
//

import SwiftUI
import SFSafeSymbols

extension WhatsNewView {
    @ViewBuilder
    func featuresContent() -> some View {
        WhatsNewFeatureRow(
            title: .localizable(.linkedStorageTitle),
            description: .localizable(.whatsNewLinkedStorageSyncDescription),
        ) {
            Image(systemSymbol: .exclamationmarkTriangleFill)
                .resizable()
                .symbolRenderingMode(.hierarchical)
        }
    }

    @ViewBuilder
    func allFeaturesList() -> some View {
        VStack(spacing: 0) {
            ScrollView {
                LazyVStack(alignment: .leading, spacing: 20) {
                    WhatsNewVersionSection(version: "v3.1.2") {
                        featuresContent()
                    }
                    WhatsNewVersionSection(version: "v3.1.0") {
                        WhatsNewFeatureRow(
                            title: .localizable(.myFilesHideAction),
                            description: .localizable(.whatsNewHideMyFilesDescription),
                        ) {
                            Image(systemName: "eye.slash")
                                .resizable()
                                .symbolRenderingMode(.hierarchical)
                        }
                    }
                    WhatsNewVersionSection(version: "v3.0.1") {
                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewFreehandStrokeControlTitle),
                            description: .localizable(.whatsNewFreehandStrokeControlDescription),
                        ) {
                            Image(systemName: "pencil.tip")
                                .resizable()
                                .symbolRenderingMode(.hierarchical)
                        }

#if os(macOS)
                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewFileMarqueeSelectionTitle),
                            description: .localizable(.whatsNewFileMarqueeSelectionDescription),
                        ) {
                            Image(systemName: "rectangle.dashed")
                                .resizable()
                                .symbolRenderingMode(.hierarchical)
                        }
#elseif os(iOS)
                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewAutomaticBackupsTitle),
                            description: .localizable(.whatsNewAutomaticBackupsDescription),
                        ) {
                            Image(systemSymbol: .clockArrowCirclepath)
                                .resizable()
                                .symbolRenderingMode(.hierarchical)
                        }
#endif
                    }
                    WhatsNewVersionSection(version: "v3.0.0") {
                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewNativeExperienceTitle),
                            description: .localizable(.whatsNewNativeExperienceDescription),
                        ) {
                            Image(systemSymbol: .gaugeWithDotsNeedle67percent)
                                .resizable()
                                .symbolRenderingMode(.hierarchical)
                        }

                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewCollapsibleControlsTitle),
                            description: .localizable(.whatsNewCollapsibleControlsDescription),
                        ) {
                            Image(systemName: "chevron.up.chevron.down")
                                .resizable()
                                .symbolRenderingMode(.hierarchical)
                        }
                    }
                    WhatsNewVersionSection(version: "v2.5.1") {
                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewHEIFImagePasteTitle),
                            description: .localizable(.whatsNewHEIFImagePasteDescription),
                        ) {
                            Image(systemName: "photo.badge.plus")
                                .resizable()
                                .symbolRenderingMode(.hierarchical)
                        }
                    }
                    WhatsNewVersionSection(version: "v2.5.0") {
#if os(macOS)
                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewViewerTitle),
                            description: .localizable(.whatsNewViewerDescription),
                        ) {
                            Image(systemName: "macwindow.on.rectangle")
                                .resizable()
                                .symbolRenderingMode(.hierarchical)
                        }
#endif

                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewSelectedImageExportTitle),
                            description: .localizable(.whatsNewSelectedImageExportDescription),
                        ) {
                            Image(systemName: "square.dashed")
                                .resizable()
                                .symbolRenderingMode(.hierarchical)
                        }
                    }
                    WhatsNewVersionSection(version: "v2.4.1") {
                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewNativeColorPickerTitle),
                            description: .localizable(.whatsNewNativeColorPickerDescription),
                        ) {
                            Image(systemName: "eyedropper")
                                .resizable()
                                .symbolRenderingMode(.hierarchical)
                        }
                    }
                    WhatsNewVersionSection(version: "v2.4.0") {
                        WhatsNewFeatureRow {
                            CloudStorageProviderIcon(providerID: .microsoftOneDrive, size: 40)
                        } content: {
                            VStack(alignment: .leading, spacing: 4) {
                                Text(verbatim: "OneDrive")
                                    .font(.headline)
                                Text(.localizable(.whatsNewOneDriveDescription))
                                    .font(.caption)
                                    .foregroundStyle(.secondary)
                            }
                        }

                        WhatsNewFeatureRow {
                            CloudStorageProviderIcon(providerID: .dropbox, size: 40)
                        } content: {
                            VStack(alignment: .leading, spacing: 4) {
                                Text(verbatim: "Dropbox")
                                    .font(.headline)
                                Text(.localizable(.whatsNewDropboxDescription))
                                    .font(.caption)
                                    .foregroundStyle(.secondary)
                            }
                        }

                        WhatsNewFeatureRow {
                            CloudStorageProviderIcon(providerID: .webDAV, size: 40)
                        } content: {
                            VStack(alignment: .leading, spacing: 4) {
                                HStack(spacing: 6) {
                                    Text(verbatim: "WebDAV")
                                        .font(.headline)
                                    Text(.localizable(.generalBadgeBeta))
                                        .font(.caption2.bold())
                                        .foregroundStyle(.orange)
                                }
                                Text(.localizable(.whatsNewWebDAVDescription))
                                    .font(.caption)
                                    .foregroundStyle(.secondary)
                            }
                        }
                    }
                    WhatsNewVersionSection(version: "v2.3.0") {
                        WhatsNewFeatureRow(
                            title: .localizable(.paywallFeaturePresentationTitle),
                            description: .localizable(.presentationWelcomeMessage),
                        ) {
                            Image(systemName: "rectangle.stack.badge.play")
                                .resizable()
                                .symbolRenderingMode(.hierarchical)
                        }

#if os(macOS)
                        WhatsNewFeatureRow(
                            title: .localizable(.screenAnnotationTitle),
                            description: .localizable(.whatsNewScreenAnnotationDescription),
                        ) {
                            Image(systemName: "macwindow.and.pointer.arrow")
                                .resizable()
                                .symbolRenderingMode(.hierarchical)
                        }
#endif
                    }
                    WhatsNewVersionSection(version: "v2.2.8") {
                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewMediaFilesTitle),
                            description: .localizable(.whatsNewMediaFilesDescription),
                        ) {
                            Image(systemSymbol: .photoStack)
                                .resizable()
                                .symbolRenderingMode(.hierarchical)
                        }
                    }
                    WhatsNewVersionSection(version: "v2.2.1") {
                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewPerformanceImprovementsTitle),
                            description: .localizable(.whatsNewPerformanceImprovementsDescription),
                        ) {
                            Image(systemSymbol: .timer)
                                .resizable()
                                .symbolRenderingMode(.hierarchical)
                        }
                    }
                    WhatsNewVersionSection(version: "v2.2.0") {
                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewMCPServicesTitle),
                            description: .localizable(.whatsNewMCPServicesDescription),
                        ) {
                            Image(systemSymbol: .serverRack)
                                .resizable()
                                .symbolRenderingMode(.hierarchical)
                        }

                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewBetterMathToolTitle),
                            description: .localizable(.whatsNewBetterMathToolDescription),
                        ) {
                            Image(systemSymbol: .xSquareroot)
                                .resizable()
                                .symbolRenderingMode(.hierarchical)
                        }

                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewCustomToolOrderTitle),
                            description: .localizable(.whatsNewCustomToolOrderDescription),
                        ) {
                            Image(systemSymbol: {
                                if #available(macOS 13.0, iOS 16.0, *) { .arrowUpAndDownTextHorizontal } else { .arrowUpAndDownCircle }
                            }())
                                .resizable()
                                .symbolRenderingMode(.hierarchical)
                        }
                    }
                    WhatsNewVersionSection(version: "v2.1.1") {
#if os(iOS)
                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewIOSToolbarTitle),
                            description: .localizable(.whatsNewIOSToolbarDescription),
                        ) {
                            Image(systemSymbol: .ipadAndIphone)
                                .resizable()
                                .symbolRenderingMode(.hierarchical)
                        }

                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewIOSMouseControlsTitle),
                            description: .localizable(.whatsNewIOSMouseControlsDescription),
                        ) {
                            Image(systemSymbol: .computermouse)
                                .resizable()
                                .symbolRenderingMode(.hierarchical)
                        }
#else
                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewLockedFilesTitle),
                            description: .localizable(.whatsNewLockedFilesDescription),
                        ) {
                            Image(systemSymbol: .lockShield)
                                .resizable()
                                .symbolRenderingMode(.hierarchical)
                        }

                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewAIProposalCanvasTitle),
                            description: .localizable(.whatsNewAIProposalCanvasDescription),
                        ) {
                            if #available(macOS 26.1, iOS 26.1, *) {
                                Image(systemName: "rectangle.badge.sparkles")
                                    .resizable()
                                    .symbolRenderingMode(.hierarchical)
                            } else {
                                Image(systemSymbol: .sparkle)
                                    .resizable()
                                    .symbolRenderingMode(.hierarchical)
                            }
                        }
#endif
                    }
#if os(iOS)
                    WhatsNewVersionSection(version: "v2.1.0") {

                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewLockedFilesTitle),
                            description: .localizable(.whatsNewLockedFilesDescription),
                        ) {
                            Image(systemSymbol: .lockShield)
                                .resizable()
                                .symbolRenderingMode(.hierarchical)
                        }

                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewAIProposalCanvasTitle),
                            description: .localizable(.whatsNewAIProposalCanvasDescription),
                        ) {
                            if #available(macOS 26.1, iOS 26.1, *) {
                                Image(systemName: "rectangle.badge.sparkles")
                                    .resizable()
                                    .symbolRenderingMode(.hierarchical)
                            } else {
                                Image(systemSymbol: .sparkle)
                                    .resizable()
                                    .symbolRenderingMode(.hierarchical)
                            }
                        }
                    }
#endif
                    WhatsNewVersionSection(version: "v2.0.0") {
                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewAIForExcalidrawZTitle),
                            description: .localizable(.whatsNewAIForExcalidrawZDescription),
                        ) {
                            Image(systemSymbol: .sparkles)
                                .resizable()
                                .foregroundStyle(AIAppearancePalette.foregroundGradient)
                        }

                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewUpdatedSubscriptionPlansTitle),
                            description: .localizable(.whatsNewUpdatedSubscriptionPlansDescription),
                        ) {
                            Image(systemSymbol: .creditcard)
                                .resizable()
                                .symbolRenderingMode(.multicolor)
                        }
                    }

                    // MARK: - v1.7.4
                    WhatsNewVersionSection(version: "v1.7.4") {
                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewTabbedInspectorTitle),
                            description: .localizable(.whatsNewTabbedInspectorDescription),
                            icon: Image(systemSymbol: .sidebarRight)
                        )
                        
                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewCanvasSearchTitle),
                            description: .localizable(.whatsNewCanvasSearchDescription),
                            icon: Image(systemSymbol: .magnifyingglass)
                        )
                        
                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewCanvasPreferencesTitle),
                            description: .localizable(.whatsNewCanvasPreferencesDescription),
                            icon: Image(systemSymbol: .sliderHorizontal3)
                        )
                        
                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewLassoToolTitle),
                            description: .localizable(.whatsNewLassoToolDescription),
                            icon: Image(systemSymbol: .selectionPinInOut)
                        )
                        
                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewLibraryWorkflowOverhaulTitle),
                            description: .localizable(.whatsNewLibraryWorkflowOverhaulDescription),
                            icon: Image(systemSymbol: .book)
                        )
                    }
                    
                    // MARK: - v1.7.3
                    WhatsNewVersionSection(version: "v1.7.3") {
                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewUpdateExcalidrawCoreTitle),
                            description: .localizable(.whatsNewBetterDarkModeDescription),
                        ) {
                            ExcalidrawIconView()
                                .frame(height: 36)
                        }

                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewReducedAppSizeTitle),
                            description: .localizable(
                                .whatsNewReducedAppSizeDescription(
                                    Decimal(0.3).formatted(.percent.precision(.fractionLength(0)))
                                )
                            ),
                            icon: Image(systemSymbol: .externaldrive)
                        )
                    }
                    
                    // MARK: - v1.7.0
                    WhatsNewVersionSection(version: "v1.7.0") {
#if os(iOS)
                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewRedesignUITitle),
                            description: .localizable(.whatsNewRedesignUIDescription),
                            icon: Image(systemSymbol: .macwindow)
                        )
#endif
                        
                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewMoveContentToICloudDriveTitle),
                            description: .localizable(.whatsNewMoveContentToICloudDriveDescription),
                            icon: Image(systemSymbol: .externaldriveConnectedToLineBelow)
                        )
                        
                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewImportPDFTitle),
                            description: .localizable(.whatsNewImportPDFDescription),
                            icon: {
                                if #available(macOS 15.0, iOS 18.0, *) {
                                    Image(systemSymbol: .richtextPage)
                                } else {
                                    Image(systemSymbol: .docRichtext)
                                }
                            }()
                        )
                        
                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewCustomDrawingSettingsTitle),
                            description: .localizable(.whatsNewCustomDrawingSettingsDescription),
                            icon: Image(systemSymbol: .gearshape2)
                        )
                    }
                    
                    // MARK: - v1.6.1
                    WhatsNewVersionSection(version: "v1.6.1") {
                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewUpdateExcalidrawCoreTitle),
                            description: .localizable(.whatsNewUpdateExcalidrawCoreDescription)
                        ) {
                            ExcalidrawIconView()
                                .frame(height: 36)
                        }
                    }

#if os(macOS)
                    // MARK: - v1.6.0
                    WhatsNewVersionSection(version: "v1.6.0") {
                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewRedesignUITitle),
                            description: .localizable(.whatsNewRedesignUIDescription),
                            icon: Image(systemSymbol: .macwindow)
                        )
                        
                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewEnhanceInteractiveExperienceTitle),
                            description: .localizable(.whatsNewEnhanceInteractiveExperienceDescription),
                            icon: Image(systemSymbol: .cursorarrowMotionlines)
                        )
                    }
                    // MARK: - v1.5.1
                    WhatsNewVersionSection(version: "v1.5.1") {
                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewCustomFontTitle),
                            description: .localizable(.whatsNewCustomFontDescription),
                            icon: Image(systemSymbol: .character)
                        )
                    }
#endif

                    // MARK: - v1.4.5
                    WhatsNewVersionSection(version: "v1.4.5") {
                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewLiveCollaborationCompabilityTitle),
                            description: .localizable(.whatsNewLiveCollaborationCompabilityDescription),
                            icon: Image(systemSymbol: .person2CropSquareStack)
                        )
                #if os(macOS)
                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewSidebarFilesMultiSelectTitle),
                            description: .localizable(.whatsNewSidebarFilesMultiSelectDescription),
                            icon: Image(systemSymbol: .filemenuAndSelection)
                        )
                #endif
                    }
                    
                    // MARK: - v1.4.4
                    WhatsNewVersionSection(version: "v1.4.4") {
                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewLiveCollaborationTitle),
                            description: .localizable(.whatsNewLiveCollaborationDescription),
                            icon: Image(systemSymbol: .person2CropSquareStack)
                        )

                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewElementLinksTitle),
                            description: .localizable(.whatsNewElementLinksDescription),
                            icon: Image(systemSymbol: .link)
                        )

                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewExportDarkPNGTitle),
                            description: .localizable(.whatsNewExportDarkPNGDescription),
                            icon: Image(systemSymbol: .photoFillOnRectangleFill)
                        )
                        
#if os(macOS)
                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewCustomFileSortingTitle),
                            description: .localizable(.whatsNewCustomFileSortingDescription),
                            icon: Image(systemSymbol: {
                                if #available(macOS 13.0, *) { .arrowUpAndDownTextHorizontal } else { .arrowUpAndDownCircle }
                            }())
                        )
#endif
                    }
                    // MARK: - v1.4.1
                    WhatsNewVersionSection(version: "v1.4.1") {
                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewSearchableAndSpotlightTitle),
                            description: .localizable(.whatsNewSearchableAndSpotlightDescription),
                            icon: Image(systemSymbol: .magnifyingglass)
                        )
#if os(macOS)
                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewCustomFileSortingTitle),
                            description: .localizable(.whatsNewCustomFileSortingDescription),
                            icon: Image(systemSymbol: {
                                if #available(macOS 13.0, *) { .arrowUpAndDownTextHorizontal } else { .arrowUpAndDownCircle }
                            }())
                        )
#endif
                    }
                    // MARK: - v1.3.1
                    WhatsNewVersionSection(version: "v1.3.1") {
                            WhatsNewFeatureRow(
                                title: .localizable(.whatsNewSubgroupsSupportTitle),
                                description: .localizable(.whatsNewSubgroupsSupportDescription)
                            ) {
                                Image(systemSymbol: .listBulletIndent)
                                    .resizable()
                                    .scaledToFit()
                                    .padding(.leading, 2)
                            }
                            
                            WhatsNewFeatureRow(
                                title: .localizable(.whatsNewSupportLocalFoldersTitle),
                                description: .localizable(.whatsNewSupportLocalFoldersDescription),
                                icon: Image(systemSymbol: .folder)
                            )
                            
                            
                            WhatsNewFeatureRow(
                                title: .localizable(.whatsNewSupportMathTitle),
                                description: .localizable(.whatsNewSupportMathDescription),
                                icon: Image(systemSymbol: .xSquareroot)
                            )
                            
                            WhatsNewFeatureRow(
                                title: .localizable(.whatsNewNewDrawFromClipboardTitle),
                                description: .localizable(.whatsNewNewDrawFromClipboardDescription),
                                icon: Image(systemSymbol: .docOnClipboard)
                            )
                            
                            
#if os(iOS)
                            if #available(iOS 17.0, *) {
                                WhatsNewFeatureRow(
                                    title: .localizable(.whatsNewApplePencilToolbarTitle),
                                    description: .localizable(.whatsNewApplePencilToolbarDescrition),
                                    icon: Image(systemSymbol: .applepencilTip)
                                )
                            } else {
                                WhatsNewFeatureRow(
                                    title: .localizable(.whatsNewApplePencilToolbarTitle),
                                    description: .localizable(.whatsNewApplePencilToolbarDescrition),
                                    icon: Image(systemSymbol: .pencilTip)
                                )
                            }
#endif
                    }
                    // MARK: - v1.2.9
                    WhatsNewVersionSection(version: "v1.2.9") {
                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewFallbackExcalifontTitle),
                            description: .localizable(.whatsNewFallbackExcalifontDescription),
                            icon: Image(systemSymbol: .characterCursorIbeam)
                        ) {
                            if let url = URL(string: "https://pub-2983ae3d3c894bd08530707492e919db.r2.dev/Fallback Excalifont 720p.mov") {
                                if #available(macOS 13.0, iOS 16.0, *) {
                                    NavigationLink(value: Route.video(url)) {
                                        WhatsNewRowMediaPreviewView(url: url)
                                    }
                                    .buttonStyle(.borderless)
                                } else {
                                    Button {
                                        route = .video(url)
                                    } label: {
                                        WhatsNewRowMediaPreviewView(url: url)
                                    }
                                    .buttonStyle(.borderless)
                                }
                            }
                        }
                        
                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewMoreToolsSupportTitle),
                            description: .localizable(.whatsNewMoreToolsSupportDescription)
                        ) {
                            if #available(macOS 15.0, iOS 18.0, *) {
                                Image(systemName: "xmark.triangle.circle.square")
                                    .resizable()
                            } else {
                                Image(systemSymbol: .shippingbox)
                                    .resizable()
                            }
                        }
                        
                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewLosslessPDFExportTitle),
                            description: .localizable(.whatsNewLosslessPDFExportDescription),
                            icon: Image(systemSymbol: .scribble)
                        )
                    }
                    // MARK: - v1.2.8
                    WhatsNewVersionSection(version: "v1.2.8") {
                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewMoreI18nSupportTitle),
                            description: .localizable(.whatsNewMoreI18nSupportDescription),
                            icon: Image(systemSymbol: .docRichtext)
                        )
                    }
                    // MARK: - v1.2.7
                    WhatsNewVersionSection(version: "v1.2.7") {
                        WhatsNewFeatureRow(
                            title: .localizable(.whatsnewMultiTouchTitle),
                            // 当使用两根手指触碰屏幕，将进行一次undo操作；当使用三根手指触碰屏幕，将进行一次redo操作
                            description: .localizable(.whatsnewMultiTouchDescription),
                            icon: Image(systemSymbol: .handTapFill)
                        )
                        WhatsNewFeatureRow(
                            title: .localizable(.whatsnewExportPDFTitle),
                            description: .localizable(.whatsnewExportPDFDescription),
                            icon: Image(systemSymbol: .docRichtext)
                        )
                        
                        WhatsNewFeatureRow(
                            title: .localizable(.whatsnewExportImageWithoutBackgroundTitle),
                            description: .localizable(.whatsnewExportImageWithoutBackgroundDescription),
                            icon: Image(systemSymbol: .photoOnRectangle)
                        )
                        WhatsNewFeatureRow(
                            title: .localizable(.whatsnewApplePencilSupportTitle),
                            description: .localizable(.whatsnewApplePencilSupportDescription),
                            icon: Image(systemSymbol: .applepencil)
                        )
                        WhatsNewFeatureRow(
                            title: .localizable(.whatsnewAccesibleWithoutNetworkTitle),
                            description: .localizable(.whatsnewAccesibleWithoutNetworkDescription),
                            icon: Image(systemSymbol: .wifiSlash)
                        )
                    }
                    // MARK: - v1.2.3
                    WhatsNewVersionSection(version: "v1.2.3") {
                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewItemMultiplatformTitle),
                            description: .localizable(.whatsNewItemMultiplatformDescription)
                        ) {
                            if #available(macOS 13.0, iOS 16.1, *) {
                                Image(systemSymbol: .macbookAndIphone)
                                    .resizable()
                            } else {
                                Image(systemSymbol: .ipadAndIphone)
                                    .resizable()
                            }
                        }
                        
                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewItemPreventImageAutoInvertTitle),
                            description: .localizable(.whatsNewItemPreventImageAutoInvertDescription),
                            icon: Image(systemSymbol: .photoOnRectangle)
                        )
                        
                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewItemFileLoadPerformanceTitle),
                            description: .localizable(.whatsNewItemFileLoadPerformanceDescription),
                            icon: Image(systemSymbol: .timer)
                        )
                        
                        WhatsNewFeatureRow(
                            title: .localizable(.whatsNewIcloudSyncTitle),
                            description: .localizable(.whatsNewIcloudSyncDescription),
                            icon: Image(systemSymbol: .icloud)
                        )
                    }
                }
                .padding(.top, 20)
                .padding(.bottom, 40)

#if os(macOS)
                HStack {
                    Spacer()

                    changeLogLink()
                }
                .padding(.horizontal, 40)
                .padding(.bottom, 24)
#endif
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
#if !os(macOS)
        .toolbar {
            ToolbarItem(placement: .confirmationAction) {
                changeLogLink()
            }
        }
#endif
    }

    @ViewBuilder
    private func changeLogLink() -> some View {
        Link(destination: URL(string: "https://github.com/chocoford/ExcalidrawZ/blob/main/CHANGELOG.md")!) {
            HStack(spacing: 2) {
                Text("Change Log")
                Image(systemSymbol: .arrowRight)
            }
        }
        .hoverCursor(.link)
    }
}

struct WhatsNewVersionSection: View {
    @Environment(\.containerHorizontalSizeClass) var containerHorizontalSizeClass

    var version: String
    var content: AnyView
    
    init<Content: View>(
        version: String,
        @ViewBuilder content: () -> Content
    ) {
        self.version = version
        self.content = AnyView(content())
    }
    
    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            Section {
                content
                    .padding(.horizontal, containerHorizontalSizeClass == .compact ? 10 : 40)
            } header: {
                VStack(alignment: .leading, spacing: 4) {
                    Text(version)
                        .font(.headline)
                        .padding(.horizontal, containerHorizontalSizeClass == .compact ? 10 : 20)
                    Divider()
                }
            }
        }
    }
}

#Preview {
    WhatsNewView()
}
