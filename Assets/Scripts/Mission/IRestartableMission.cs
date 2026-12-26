// R tuşuyla yeniden başlatılabilen saha görevi. MissionDirector'ı olmayan bölümler uygular.
// İstek görev bitmeden geldiyse görev onu yok sayar.
public interface IRestartableMission : IFieldMission
{
    void RequestRestart();
}
