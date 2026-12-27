// InfoPanel.RTSS v1.2.2 - RTSS FPS Monitoring Plugin with Auto-Benchmark Mode
using InfoPanel.Plugins;
using InfoPanel.RTSS.Services;
using InfoPanel.RTSS.Models;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace InfoPanel.RTSS
{
    /// <summary>
    /// RTSS-only performance monitoring plugin for InfoPanel.
    /// Provides real-time FPS, frame times, and comprehensive gaming metrics through RTSS shared memory integration.
    /// Supports enhanced metrics including graphics API detection, game categorization, and advanced performance statistics.
    /// </summary>
    public class InfoPanelRTSS : BasePlugin
    {
        #region BasePlugin Properties

        public override TimeSpan UpdateInterval => TimeSpan.FromSeconds(1);
        
        // InfoPanel integration: Expose config file path for "Open Config" button
        public override string? ConfigFilePath => _configFilePath;

        #endregion

        #region Private Fields

        private string? _configFilePath; // Set in constructor using assembly path
        private RTSSMonitoringService? _rtssMonitoringService;
        private SensorManagementService? _sensorService;
        private SystemInformationService? _systemInfoService;
        private ConfigurationService? _configService;
        private FileLoggingService? _fileLogger;
        private CancellationTokenSource? _cancellationTokenSource;
        
        #endregion

        #region Plugin Id

        // Sensor keys start with the plugin id, so changing it unbinds the sensors on users' panels.
        private const string LegacyPluginId = "InfoPanel.RTSS";

        // InfoPanel 2.x refuses ids starting with "infopanel." (reserved for its built-in sources).
        private const string PluginIdV2 = "rtss-plugin";

        // IPluginActionStates is only in the 2.x SDK. The host supplies the SDK assembly, so this tells which one we run in.
        private static string PluginId =>
            typeof(IPlugin).Assembly.GetType("InfoPanel.Plugins.IPluginActionStates") != null ? PluginIdV2 : LegacyPluginId;

        #endregion

        #region Constructor

        public InfoPanelRTSS() : base(PluginId, "InfoPanel RTSS Monitor", "Advanced RTSS-based performance monitoring plugin for InfoPanel")
        {
            // Set config file path only (InfoPanel integration pattern)
            // Use InfoPanel.RTSS.ini (not InfoPanel.RTSS.dll.ini) to match template filename
            var assembly = System.Reflection.Assembly.GetExecutingAssembly();
            string assemblyPath = assembly.ManifestModule.FullyQualifiedName;
            
            // Remove .dll extension: "InfoPanel.RTSS.dll" → "InfoPanel.RTSS.ini"
            _configFilePath = assemblyPath.Replace(".dll", ".ini");
            
            // Services will be created in Initialize() to support reload functionality
        }

        #endregion

        #region BasePlugin Overrides

        /// <summary>
        /// Loads comprehensive RTSS sensors into the InfoPanel framework.
        /// </summary>
        public override void Load(List<InfoPanel.Plugins.IPluginContainer> containers)
        {
            if (_sensorService == null || _fileLogger == null) return;
            
            try
            {
                _sensorService.CreateAndRegisterSensors(containers);
                _fileLogger.LogInfo("RTSS sensors loaded successfully");
            }
            catch (Exception ex)
            {
                _fileLogger.LogError("Error loading sensors", ex);
            }
        }

        /// <summary>
        /// Not implemented; UpdateAsync is used instead for async operations.
        /// </summary>
        public override void Update() => throw new NotImplementedException();

        /// <summary>
        /// Updates system information sensors while RTSS monitoring runs independently.
        /// </summary>
        public override async Task UpdateAsync(CancellationToken cancellationToken)
        {
            if (_systemInfoService == null || _sensorService == null || _rtssMonitoringService == null || _fileLogger == null) return;
            
            try
            {
                // Update system sensors (GPU, resolution, etc.)
                var systemInfo = _systemInfoService.GetSystemInformation();
                _sensorService.UpdateSystemSensors(systemInfo);

                // Update benchmark mode sensor (v1.2.0)
                _sensorService.UpdateBenchmarkModeSensor(
                    _rtssMonitoringService.HasBenchmarkModeWriteAccess,
                    _rtssMonitoringService.IsBenchmarkManagerInitialized
                );

                await Task.Delay(100, cancellationToken).ConfigureAwait(false); // Basic throttling

                // RTSS monitoring service handles all performance monitoring independently  
                // Performance sensors are updated via event handlers
            }
            catch (Exception ex)
            {
                _fileLogger.LogError("UpdateAsync error", ex);
            }
        }

        /// <summary>
        /// Initializes the RTSS performance monitoring plugin and starts background monitoring.
        /// </summary>
        public override void Initialize()
        {
            try
            {
                // Clean up any existing services (for reload scenario)
                CleanupServices();
                
                // Create all services fresh (reads updated INI)
                _configService = new ConfigurationService(_configFilePath);
                _configService.LogCurrentSettings();
                _fileLogger = new FileLoggingService(_configService);
                
                _fileLogger.LogInfo("=== RTSS Performance Monitoring Plugin Initialize() ===");
                _fileLogger.LogInfo($"Config file: {_configFilePath}");
                
                _systemInfoService = new SystemInformationService(_fileLogger);
                _sensorService = new SensorManagementService(_configService, _fileLogger);
                _rtssMonitoringService = new RTSSMonitoringService(_configService, _fileLogger);
                
                // Subscribe to events
                _rtssMonitoringService.MetricsUpdated += OnMetricsUpdated;
                _rtssMonitoringService.EnhancedMetricsUpdated += OnEnhancedMetricsUpdated;
                
                // Initialize and start monitoring
                _cancellationTokenSource = new CancellationTokenSource();
                var systemInfo = _systemInfoService.GetSystemInformation();
                _fileLogger.LogSystemInfo("Information", $"GPU: {systemInfo.GpuName}, Display: {systemInfo.Resolution}@{systemInfo.RefreshRate}Hz");
                
                // Start RTSS shared memory monitoring
                _ = Task.Run(async () => await _rtssMonitoringService.StartMonitoringAsync(_cancellationTokenSource.Token).ConfigureAwait(false));
                _fileLogger.LogInfo("RTSS shared memory monitoring started");
                
                _fileLogger.LogInfo("RTSS Plugin initialization completed successfully");
            }
            catch (Exception ex)
            {
                _fileLogger?.LogError("Error during plugin initialization", ex);
            }
        }

        /// <summary>
        /// Closes the plugin by disposing resources.
        /// </summary>
        public override void Close() => Dispose();

        #endregion

        #region Event Handlers

        /// <summary>
        /// Handles metrics updates from the RTSS monitoring service.
        /// </summary>
        private void OnMetricsUpdated(double fps, double frameTime, double onePercentLow, string windowTitle, int processId)
        {
            if (_sensorService == null || _fileLogger == null) return;
            
            try
            {
                // Create performance metrics object
                var performance = new PerformanceMetrics
                {
                    Fps = (float)fps,
                    FrameTime = (float)frameTime,
                    OnePercentLowFps = (float)onePercentLow
                };

                _sensorService.UpdatePerformanceSensors(performance);
                
                // Handle window title updates based on whether we have an active game
                if (processId > 0)
                {
                    // Game is running - use normal window sensor update
                    var window = new WindowInformation
                    {
                        ProcessId = (uint)processId,
                        WindowTitle = windowTitle,
                        WindowHandle = new IntPtr(1), // Valid when we have a PID
                        IsFullscreen = true // Valid when RTSS is monitoring a process
                    };
                    _sensorService.UpdateWindowSensor(window);
                }
                else
                {
                    // No game running - directly set the configured default message
                    _sensorService.UpdateWindowTitle(windowTitle);
                    
                    // Reset enhanced sensors when no game is running to prevent stuck values
                    _sensorService.ResetEnhancedSensors();
                }
                
                _fileLogger.LogDebug($"Performance metrics updated - FPS: {fps:F1}, 1% Low: {onePercentLow:F1}, Game: {windowTitle}");
            }
            catch (Exception ex)
            {
                _fileLogger.LogError("Error in OnMetricsUpdated", ex);
            }
        }

        /// <summary>
        /// Handles enhanced metrics updates from the RTSS monitoring service with comprehensive gaming data.
        /// </summary>
        private void OnEnhancedMetricsUpdated(RTSSCandidate candidate)
        {
            if (_sensorService == null || _fileLogger == null) return;
            
            try
            {
                // Enhanced metrics logging for new native statistics
                _fileLogger.LogDebug($"=== Enhanced Metrics Update ===");
                _fileLogger.LogDebug($"Process: PID {candidate.ProcessId} ({candidate.ProcessName})");
                _fileLogger.LogDebug($"Performance: FPS {candidate.Fps:F1}, Frame Time {candidate.FrameTimeMs:F2}ms");
                _fileLogger.LogDebug($"RTSS Native Stats: Min={candidate.MinFps:F1}, Avg={candidate.AvgFps:F1}, Max={candidate.MaxFps:F1}, 1% Low={candidate.OnePercentLowFps:F1} FPS");
                _fileLogger.LogDebug($"Graphics: {candidate.GraphicsAPI} | Resolution: {candidate.ResolutionString} | {candidate.ArchitectureString}");
                _fileLogger.LogDebug($"State: Foreground {candidate.IsForeground}, 3D App: {candidate.Is3DApplication}");
                
                // Update the enhanced sensors with the full RTSSCandidate data
                _sensorService.UpdateEnhancedSensors(candidate);
            }
            catch (Exception ex)
            {
                _fileLogger.LogError("Error in OnEnhancedMetricsUpdated", ex);
            }
        }

        #endregion

        #region Cleanup and Disposal

        /// <summary>
        /// Cleans up services to prepare for reload or disposal.
        /// </summary>
        private void CleanupServices()
        {
            try
            {
                _fileLogger?.LogInfo("Cleaning up services for reload...");
                
                // Unsubscribe events
                if (_rtssMonitoringService != null)
                {
                    _rtssMonitoringService.MetricsUpdated -= OnMetricsUpdated;
                    _rtssMonitoringService.EnhancedMetricsUpdated -= OnEnhancedMetricsUpdated;
                }
                
                // Stop monitoring
                _cancellationTokenSource?.Cancel();
                _rtssMonitoringService?.StopMonitoringAsync().Wait(TimeSpan.FromSeconds(2));
                
                // Dispose services
                _rtssMonitoringService?.Dispose();
                _cancellationTokenSource?.Dispose();
                
                // Clear references
                _rtssMonitoringService = null;
                _sensorService = null;
                _systemInfoService = null;
                _configService = null;
                _cancellationTokenSource = null;
                
                // Note: Keep _fileLogger for last to allow logging during cleanup
                _fileLogger?.LogInfo("Service cleanup completed successfully");
                _fileLogger?.Dispose();
                _fileLogger = null;
                
                // Allow cleanup to complete
                Task.Delay(100).Wait();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[RTSS Plugin] Cleanup error: {ex.Message}");
            }
        }

        #endregion

        #region IDisposable Implementation

        private bool _disposed = false;

        protected virtual void Dispose(bool disposing)
        {
            if (!_disposed)
            {
                if (disposing)
                {
                    CleanupServices();
                }
                _disposed = true;
            }
        }

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        #endregion
    }
}
